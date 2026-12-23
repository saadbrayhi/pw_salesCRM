using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Parameters = vn_crm.s.Common.CrmConstants.Parameters;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.CustomApi
{
    public sealed class EditOpportunityLine : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            try
            {
                OpportunityCommand.RequireRoot(plugin.Context, CrmConstants.CustomApis.EditOpportunityLine);
                ApplyChange(plugin, LineCommandData.Read(plugin.Context, plugin.Tracing));
            }
            catch (Exception error)
            {
                throw CrmExeption.FromApiFailure(error, plugin.Context.CorrelationId, plugin.Tracing,
                    "The Line change could not be completed. Refresh the Opportunity and check the Line before retrying.");
            }
        }

        private static void ApplyChange(PluginContext plugin, LineCommandData data)
        {
            Entity opportunity = OpportunityCommand.RetrieveOpen(plugin, data.Opportunity, Fields.Stage, Fields.Probability);
            EntityReference currency = OpportunityCommand.RequireBaseCurrency(plugin, opportunity);
            Guid caller = plugin.Context.InitiatingUserId;

            plugin.Tracing.Trace("EXT12 preparing {0}. CorrelationId: {1}", data.IsAdd ? "Add" : "Remove", plugin.Context.CorrelationId);
            Entity target = data.IsAdd
                ? PrepareAdd(plugin, data, opportunity, currency, caller)
                : PrepareRemove(plugin, data, opportunity, caller);

            TransactionCoordinator.CompareAndBump(plugin, opportunity.Id, data.ExpectedRowVersion);
            ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, target, caller,
                data.IsAdd ? CrmConstants.Messages.Create : CrmConstants.Messages.Delete);

            PricingService.OpportunityAmounts amounts = OpportunityLineTotals.Read(plugin, opportunity, currency);
            bool clearedApproval = CurrentApproval.InvalidateForLineChange(plugin, opportunity);
            Entity update = BuildAggregateUpdate(opportunity.Id, amounts, clearedApproval);
            DateTime issuedOn = DateTime.UtcNow;
            ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, update, caller);

            Entity saved = plugin.Service.Retrieve(Tables.Opportunity, opportunity.Id,
                new ColumnSet(Fields.Total, Fields.MaxDiscount, Fields.LastProgressOn, Fields.CurrentApproval,
                    Fields.Stage, Fields.Probability));
            DateTime? progress = saved.GetAttributeValue<DateTime?>(Fields.LastProgressOn);
            if (saved.GetAttributeValue<Money>(Fields.Total)?.Value != amounts.Total ||
                saved.GetAttributeValue<decimal?>(Fields.MaxDiscount) != amounts.MaxDiscount ||
                !progress.HasValue || progress.Value < issuedOn.AddSeconds(-1) || progress.Value > DateTime.UtcNow.AddSeconds(1) ||
                saved.GetAttributeValue<EntityReference>(Fields.CurrentApproval) != null ||
                saved.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value != opportunity.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value ||
                saved.GetAttributeValue<int?>(Fields.Probability) != opportunity.GetAttributeValue<int?>(Fields.Probability))
                throw CrmExeption.Create("CRM006", "The saved Line totals or approval pointer could not be verified.", plugin.Context.CorrelationId);

            plugin.Context.OutputParameters[Parameters.LineId] = data.LineId;
            plugin.Context.OutputParameters[Parameters.Total] = amounts.Total;
            plugin.Context.OutputParameters[Parameters.WasAlreadyApplied] = false;
            plugin.Context.OutputParameters[Parameters.CorrelationId] = plugin.Context.CorrelationId.ToString("D");
        }

        internal static Entity BuildAggregateUpdate(Guid opportunityId, PricingService.OpportunityAmounts amounts, bool clearApproval)
        {
            var update = new Entity(Tables.Opportunity, opportunityId)
            {
                [Fields.Total] = new Money(amounts.Total),
                [Fields.MaxDiscount] = amounts.MaxDiscount
            };
            if (clearApproval)
                update[Fields.CurrentApproval] = null;
            return update;
        }

        internal static Entity PrepareAdd(PluginContext plugin, LineCommandData data, Entity opportunity,
            EntityReference currency, Guid salesCaller)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            CallerAuthorization.RequireTablePrivileges(plugin, salesCaller, Tables.OpportunityLine,
                PrivilegeType.Create, PrivilegeType.Read, PrivilegeType.Append);
            if (owner.Id != salesCaller)
                CallerAuthorization.RequireTablePrivileges(plugin, salesCaller, Tables.OpportunityLine, PrivilegeType.Assign);

            CallerAuthorization.RequireRecordAccess(plugin, data.Opportunity, AccessRights.AppendToAccess, salesCaller);
            IOrganizationService caller = CallerAuthorization.GetSalesCallerService(plugin, salesCaller);
            if (FindLine(caller, data) != null)
                throw CrmExeption.Create("CRM010", "This Line identifier is already in use. Check the saved Line.", correlationId);

            EntityReference productRef = new EntityReference(Tables.Product, data.ProductId.Value);
            plugin.Tracing.Trace("EXT12 checking Product organization privileges. CorrelationId: {0}", correlationId);
            CallerAuthorization.RequireOrganizationPrivileges(plugin, caller, salesCaller, Tables.Product, PrivilegeType.Read, PrivilegeType.AppendTo);
            Entity product = caller.Retrieve(productRef.LogicalName, productRef.Id,
                new ColumnSet(Fields.Name, Fields.Sku, Fields.UnitPrice, Fields.StateCode, Fields.TransactionCurrencyId));

            ProductRules.ValidateActive(product.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value ?? -1, correlationId);
            string name = product.GetAttributeValue<string>(Fields.Name);
            string sku = product.GetAttributeValue<string>(Fields.Sku);
            ProductRules.ValidateName(name, correlationId);
            ProductRules.ValidateSku(sku, correlationId);
            Money price = product.GetAttributeValue<Money>(Fields.UnitPrice);
            if (!OpportunityCommand.MatchesCurrency(product, currency))
                throw CrmExeption.Create("CRM008", "The Product must use the environment base currency.", correlationId);

            decimal maxDiscount = CrmConfiguration.ReadRequiredDecimal(plugin, CrmConfiguration.MaxDiscount);
            PricingService.LineAmounts amounts = PricingService.CalculateLine(data.Quantity.Value, price?.Value,
                data.DiscountPercent.Value, maxDiscount, correlationId);

            return new Entity(Tables.OpportunityLine, data.LineId)
            {
                [Fields.Name] = name,
                [Fields.Opportunity] = data.Opportunity,
                [Fields.Product] = productRef,
                [Fields.OwnerId] = owner,
                [Fields.TransactionCurrencyId] = currency,
                [Fields.SnapshotName] = name,
                [Fields.SnapshotSku] = sku,
                [Fields.UnitPrice] = new Money(price.Value),
                [Fields.Quantity] = data.Quantity.Value,
                [Fields.DiscountPercent] = data.DiscountPercent.Value,
                [Fields.GrossAmount] = new Money(amounts.Gross),
                [Fields.DiscountAmount] = new Money(amounts.DiscountAmount),
                [Fields.NetAmount] = new Money(amounts.Net)
            };
        }

        internal static Entity PrepareRemove(PluginContext plugin, LineCommandData data, Entity opportunity, Guid salesCaller)
        {
            CallerAuthorization.RequireTablePrivileges(plugin, salesCaller, Tables.OpportunityLine, PrivilegeType.Read, PrivilegeType.Delete);
            Entity line = FindLine(CallerAuthorization.GetSalesCallerService(plugin, salesCaller), data);
            EntityReference parentOwner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference parentBusinessUnit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            EntityReference lineOwner = line?.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference lineBusinessUnit = line?.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);

            if (line == null || lineOwner?.LogicalName != Tables.SystemUser || lineOwner.Id != parentOwner.Id ||
                lineBusinessUnit?.Id != parentBusinessUnit.Id)
            {
                throw CrmExeption.Create("CRM010", "An eligible Line was not found on this Opportunity. Refresh before retrying.",
                    plugin.Context.CorrelationId);
            }

            CallerAuthorization.RequireRecordAccess(plugin, line.ToEntityReference(), AccessRights.ReadAccess | AccessRights.DeleteAccess, salesCaller);
            return new Entity(line.LogicalName, line.Id);
        }

        internal static Entity FindLine(IOrganizationService service, LineCommandData data, params string[] fields)
        {
            QueryExpression query = new QueryExpression(Tables.OpportunityLine)
            {
                ColumnSet = new ColumnSet(Fields.OwnerId, Fields.OwningBusinessUnit),
                TopCount = 1
            };
            query.ColumnSet.AddColumns(fields);
            query.Criteria.AddCondition(Fields.OpportunityLineId, ConditionOperator.Equal, data.LineId);
            query.Criteria.AddCondition(Fields.Opportunity, ConditionOperator.Equal, data.Opportunity.Id);

            EntityCollection results = service.RetrieveMultiple(query);
            return results.Entities.Count == 0 ? null : results.Entities[0];
        }

        internal sealed class LineCommandData
        {
            public EntityReference Opportunity { get; private set; }
            public bool IsAdd { get; private set; }
            public string ExpectedRowVersion { get; private set; }
            public Guid LineId { get; private set; }
            public Guid? ProductId { get; private set; }
            public decimal? Quantity { get; private set; }
            public decimal? DiscountPercent { get; private set; }

            public static LineCommandData Read(IPluginExecutionContext context, ITracingService tracing = null)
            {
                ParameterCollection parameters = context.InputParameters;
                Guid correlationId = context.CorrelationId;
                EntityReference opportunity = Require<EntityReference>(parameters, Parameters.Target, correlationId);
                string operation = Require<string>(parameters, Parameters.Operation, correlationId);
                Guid lineId = Require<Guid>(parameters, Parameters.LineId, correlationId);

                if (opportunity.LogicalName != Tables.Opportunity || opportunity.Id == Guid.Empty ||
                    (operation != "Add" && operation != "Remove") || lineId == Guid.Empty)
                    throw CrmExeption.Create("CRM010", "A valid bound Opportunity, operation and Line identifier are required.", correlationId);

                parameters.TryGetValue(Parameters.ExpectedRowVersion, out object version);
                LineCommandData data = new LineCommandData
                {
                    Opportunity = opportunity,
                    IsAdd = operation == "Add",
                    LineId = lineId,
                    ExpectedRowVersion = TransactionCoordinator.NormalizeRowVersion(version as string, correlationId)
                };

                if (data.IsAdd)
                {
                    data.ProductId = Require<Guid>(parameters, Parameters.ProductId, correlationId);
                    data.Quantity = Require<decimal>(parameters, Parameters.Quantity, correlationId);
                    data.DiscountPercent = Require<decimal>(parameters, Parameters.DiscountPercent, correlationId);

                    if (data.ProductId == Guid.Empty)
                        throw CrmExeption.Create("CRM008", "An active Product is required.", correlationId);
                }
                else if (HasUnexpectedRemoveParameters(context, tracing))
                {
                    throw CrmExeption.Create("CRM010", "Product, Quantity and Discount Percent are Add parameters.", correlationId);
                }

                return data;
            }

            private static bool HasUnexpectedRemoveParameters(IPluginExecutionContext context, ITracingService tracing)
            {
                bool unexpected = false;
                foreach (string name in new[] { Parameters.ProductId, Parameters.Quantity, Parameters.DiscountPercent })
                {
                    bool present = context.InputParameters.TryGetValue(name, out object value);
                    // Remove's omitted parameters arrive as typed defaults indistinguishable from explicit defaults.
                    bool isDefaultPlaceholder = name == Parameters.ProductId
                        ? value is Guid id && id == Guid.Empty
                        : value is decimal number && number == decimal.Zero;
                    tracing?.Trace("EXT12 Remove parameter {0}. Present={1}; Type={2}; Default={3}. CorrelationId: {4}",
                        name, present, value?.GetType().Name ?? "(none)", isDefaultPlaceholder, context.CorrelationId);
                    unexpected |= value != null && !isDefaultPlaceholder;
                }
                return unexpected;
            }

            private static T Require<T>(ParameterCollection parameters, string name, Guid correlationId)
            {
                if (!parameters.TryGetValue(name, out object value) || !(value is T typed))
                    throw CrmExeption.Create("CRM008", "A valid " + name + " parameter is required.", correlationId);

                return typed;
            }
        }
    }
}
