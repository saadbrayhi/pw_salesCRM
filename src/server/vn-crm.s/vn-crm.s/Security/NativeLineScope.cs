using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.CustomApi;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private const int ActiveLineStatusReason = 1;

        private static bool IsNativeLineApprovalAncestor(IPluginExecutionContext child, IPluginExecutionContext root)
        {
            IPluginExecutionContext wrapper = child.ParentContext;
            return IsSynchronousMainOperation(root) && root.MessageName == CrmConstants.CustomApis.EditOpportunityLine &&
                child.MessageName == CrmConstants.Messages.Update && child.PrimaryEntityName == Tables.ApprovalRequest &&
                wrapper != null && wrapper != root && wrapper.ParentContext == root &&
                IsSynchronousMainOperation(wrapper) && wrapper.MessageName == child.MessageName &&
                wrapper.PrimaryEntityName == child.PrimaryEntityName && wrapper.UserId == child.UserId &&
                SharesTransactionIdentity(child, wrapper) && SharesTransactionIdentity(child, root);
        }

        private static bool IsAuthorizedNativeLineWrite(PluginContext plugin, IPluginExecutionContext root)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            EntityReference reference = ReadTargetReference(context);
            if (reference == null || reference.Id == Guid.Empty || reference.LogicalName != context.PrimaryEntityName ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != reference.Id) ||
                root.PrimaryEntityName != Tables.Opportunity)
                return DenyProtectedWrite(context, tracing, "EXT12 Target or bound table is invalid");

            var data = EditOpportunityLine.LineCommandData.Read(root);
            if (root.PrimaryEntityId != Guid.Empty && root.PrimaryEntityId != data.Opportunity.Id)
                return DenyProtectedWrite(context, tracing, "EXT12 API bound Opportunity does not match");

            bool approval = reference.LogicalName == Tables.ApprovalRequest && context.MessageName == CrmConstants.Messages.Update;
            bool parent = reference.LogicalName == Tables.Opportunity && context.MessageName == CrmConstants.Messages.Update &&
                SameReference(reference, data.Opportunity);
            bool line = reference.LogicalName == Tables.OpportunityLine && reference.Id == data.LineId &&
                (data.IsAdd ? context.MessageName == CrmConstants.Messages.Create : context.MessageName == CrmConstants.Messages.Delete);
            if (!approval && !parent && !line)
                return DenyProtectedWrite(context, tracing, "EXT12 operation, table or record is outside the bound Line command");

            Guid writer = approval
                ? CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId)
                : context.InitiatingUserId;
            bool projectedWriter = approval && context.InitiatingUserId == writer;
            Guid salesCaller = projectedWriter ? root.UserId : context.InitiatingUserId;
            tracing?.Trace("PL02 EXT12 dispatch. WriterMatches={0}; CallerMatchesAncestor={1}; WriterProjection={2}; correlation={3}.",
                context.UserId == writer, root.UserId == salesCaller, projectedWriter, context.CorrelationId);
            bool projectedDelete = line && !data.IsAdd && context.UserId != writer;
            if (projectedDelete)
            {
                TraceLineDeleteIdentity(tracing, "receiving SalesGuard", context, writer);
                if (context.ParentContext != root)
                    TraceLineDeleteIdentity(tracing, "receiving native wrapper", context.ParentContext, writer);
                TraceLineDeleteIdentity(tracing, "receiving API ancestor", root, writer);
            }

            if ((!projectedDelete && context.UserId != writer) || salesCaller == Guid.Empty || salesCaller != root.UserId ||
                (approval && salesCaller == writer) || (projectedWriter && !IsNativeLineApprovalAncestor(context, root)))
                return DenyProtectedWrite(context, tracing, "EXT12 caller or executing writer does not match");

            IOrganizationService evidence = plugin.Service;
            if (!projectedWriter)
                evidence = CallerAuthorization.GetSalesCallerService(plugin, salesCaller);
            if (!IsRegisteredMainOperation(evidence, root, typeof(EditOpportunityLine), requireExclusive: true))
                return DenyProtectedWrite(context, tracing, "EXT12 does not originate from the exclusive registered MainOperation");

            if (projectedWriter)
            {
                // Corroborate the original sales caller before opening a service for that identity.
                Entity saved = plugin.Service.Retrieve(Tables.Opportunity, data.Opportunity.Id,
                    new Microsoft.Xrm.Sdk.Query.ColumnSet(Fields.CommandSequence, "modifiedby"));
                if (!SameReference(saved.ToEntityReference(), data.Opportunity) ||
                    !HasNativeOpportunityLatch(saved, data.ExpectedRowVersion, salesCaller))
                    return DenyProtectedWrite(context, tracing, "EXT12 prior parent write cannot corroborate the sales caller");
            }

            if (projectedDelete)
            {
                if (!IsVerifiedNativeLineDeleteProjection(plugin, root))
                    return DenyProtectedWrite(context, tracing, "EXT12 caller or executing writer does not match the verified native Delete");

                // The platform identity provides metadata evidence only. Check business access as the initiating caller.
                plugin = plugin.WithService(evidence);
            }

            Entity opportunity = OpportunityCommand.RetrieveOpen(plugin, data.Opportunity, salesCaller, Fields.CommandSequence, "modifiedby");
            EntityReference currency = OpportunityCommand.RequireBaseCurrency(plugin, opportunity);
            object input = context.InputParameters[CrmConstants.Parameters.Target];
            var target = input as Entity;
            Entity actual = null;
            if (target != null && ValidateLineAuditEchoes(target))
                actual = CopyProtectedBusinessPayload(target);
            if (actual == null && !(line && !data.IsAdd && input is EntityReference))
                return DenyProtectedWrite(context, tracing, "EXT12 native Target type or audit fields are invalid");

            if (parent && actual.Contains(Fields.CommandSequence))
                return MatchesNativeOpportunityLatch(context, opportunity, actual, data.ExpectedRowVersion)
                    ? AcceptNativeLineWrite(context, tracing)
                    : DenyProtectedWrite(context, tracing, "EXT12 latch is not the exact conditional sequence update");

            // The exclusive handler only dispatches further operations after the conditional update returns.
            if (!HasNativeOpportunityLatch(opportunity, data.ExpectedRowVersion, salesCaller))
                return DenyProtectedWrite(context, tracing, "EXT12 saved parent does not corroborate a successful latch");

            if (line)
            {
                if (data.IsAdd)
                {
                    if (!NormalizeLineCreateEchoes(actual, target, opportunity))
                        return DenyProtectedWrite(context, tracing, "EXT12 Line Create owner BU, time-zone or lifecycle echo is invalid");
                    Entity expected = EditOpportunityLine.PrepareAdd(plugin, data, opportunity, currency, salesCaller);
                    return MatchesProtectedPayload(context, tracing, actual, expected) && AcceptNativeLineWrite(context, tracing);
                }

                Entity previous = EntitySnapshotHelper.RequirePreImage(context);
                if (!SameReference(previous.ToEntityReference(), reference) ||
                    !SameReference(previous.GetAttributeValue<EntityReference>(Fields.Opportunity), data.Opportunity))
                    return DenyProtectedWrite(context, tracing, "EXT12 Line Delete pre-image is not linked to the bound parent");

                EditOpportunityLine.PrepareRemove(plugin, data, opportunity, salesCaller);
                return AcceptNativeLineWrite(context, tracing);
            }

            IOrganizationService caller = CallerAuthorization.GetSalesCallerService(plugin, salesCaller);
            Entity savedLine = EditOpportunityLine.FindLine(caller, data, Fields.Product, Fields.Quantity, Fields.DiscountPercent,
                Fields.TransactionCurrencyId);
            // Only the verified handler can dispatch after a successful Delete. Absence alone proves no authorization.
            if (data.IsAdd ? !MatchesCompletedLineAdd(savedLine, data, opportunity, currency) : savedLine != null)
                return DenyProtectedWrite(context, tracing, "EXT12 saved Line state does not match the completed operation");

            Entity request = CurrentApproval.ReadForLineChange(caller, opportunity, context.CorrelationId);
            int result = request?.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value ?? -1;
            if (approval)
            {
                Entity previous = EntitySnapshotHelper.RequirePreImage(context);
                if (request == null || !SameReference(request.ToEntityReference(), reference) ||
                    !SameReference(previous.ToEntityReference(), reference) ||
                    !SameReference(previous.GetAttributeValue<EntityReference>(Fields.Opportunity), data.Opportunity) ||
                    previous.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value != result || !ApprovalRules.ShouldSupersede(result))
                    return DenyProtectedWrite(context, tracing, "EXT12 Request is not the eligible current approval");

                var expected = new Entity(Tables.ApprovalRequest, request.Id)
                {
                    [Fields.Result] = new OptionSetValue(CrmConstants.ApprovalResult.Superseded)
                };
                return MatchesProtectedPayload(context, tracing, actual, expected) && AcceptNativeLineWrite(context, tracing);
            }

            if (request != null && result != CrmConstants.ApprovalResult.Superseded &&
                result != CrmConstants.ApprovalResult.Rejected && result != CrmConstants.ApprovalResult.Cancelled)
                return DenyProtectedWrite(context, tracing, "EXT12 aggregate cannot clear an unresolved approval");

            PricingService.OpportunityAmounts amounts = OpportunityLineTotals.Read(plugin, opportunity, currency);
            Entity aggregate = EditOpportunityLine.BuildAggregateUpdate(opportunity.Id, amounts, request != null);
            if (!MatchesProtectedPayload(context, tracing, actual, aggregate))
                return false;

            target[Fields.LastProgressOn] = DateTime.UtcNow;
            return AcceptNativeLineWrite(context, tracing);
        }

        private static bool IsVerifiedNativeLineDeleteProjection(PluginContext plugin, IPluginExecutionContext root)
        {
            IPluginExecutionContext context = plugin.Context;
            IPluginExecutionContext wrapper = context.ParentContext;
            // TryResolveNestedRoot already checked the wrapper message, table, transaction, identity and Target.
            EntityReference extension = wrapper.OwningExtension;
            if (wrapper == root || extension?.LogicalName != "sdkmessageprocessingstep" || extension.Id == Guid.Empty ||
                context.UserId == Guid.Empty ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference))
                return false;

            IOrganizationService metadata = plugin.Service;
            EntityReference platformUser = new EntityReference(Tables.SystemUser, context.UserId);
            Entity step = metadata.Retrieve(extension.LogicalName, extension.Id, new ColumnSet(
                "name", "stage", "mode", "rank", "statecode", "ishidden", "impersonatinguserid",
                "createdby", "eventhandler", "sdkmessagefilterid", "sdkmessageid"));
            EntityReference handler = step.GetAttributeValue<EntityReference>("eventhandler");
            EntityReference filter = step.GetAttributeValue<EntityReference>("sdkmessagefilterid");
            EntityReference message = step.GetAttributeValue<EntityReference>("sdkmessageid");
            if (!SameReference(step.ToEntityReference(), extension) ||
                step.GetAttributeValue<string>("name") != "ObjectModel Implementation" ||
                step.GetAttributeValue<OptionSetValue>("stage")?.Value != CrmConstants.Pipeline.MainOperation ||
                step.GetAttributeValue<OptionSetValue>("mode")?.Value != CrmConstants.Pipeline.Synchronous ||
                step.GetAttributeValue<OptionSetValue>("statecode")?.Value != CrmConstants.RecordState.Active ||
                step.GetAttributeValue<int?>("rank") != 0 ||
                step.GetAttributeValue<BooleanManagedProperty>("ishidden")?.Value != true ||
                step.GetAttributeValue<EntityReference>("impersonatinguserid") != null ||
                !SameReference(step.GetAttributeValue<EntityReference>("createdby"), platformUser) ||
                handler?.LogicalName != "plugintype" || handler.Id == Guid.Empty ||
                filter?.LogicalName != "sdkmessagefilter" || filter.Id == Guid.Empty ||
                message?.LogicalName != "sdkmessage" || message.Id == Guid.Empty)
                return false;

            Entity registeredHandler = metadata.Retrieve(handler.LogicalName, handler.Id, new ColumnSet("typename", "pluginassemblyid"));
            EntityReference assembly = registeredHandler.GetAttributeValue<EntityReference>("pluginassemblyid");
            if (!SameReference(registeredHandler.ToEntityReference(), handler) ||
                registeredHandler.GetAttributeValue<string>("typename") != "Microsoft.Crm.Extensibility.InternalOperationPlugin" ||
                assembly?.LogicalName != "pluginassembly" || assembly.Id == Guid.Empty)
                return false;

            Entity registeredAssembly = metadata.Retrieve(assembly.LogicalName, assembly.Id, new ColumnSet("name", "publickeytoken"));
            Entity registeredMessage = metadata.Retrieve(message.LogicalName, message.Id, new ColumnSet("name"));
            Entity registeredFilter = metadata.Retrieve(filter.LogicalName, filter.Id,
                new ColumnSet("primaryobjecttypecode", "sdkmessageid", "createdby"));
            // The read-only creator links corroborate the execution identity supplied by the native context.
            if (!SameReference(registeredAssembly.ToEntityReference(), assembly) ||
                registeredAssembly.GetAttributeValue<string>("name") != "Microsoft.Crm.ObjectModel" ||
                !string.Equals(registeredAssembly.GetAttributeValue<string>("publickeytoken"), "31bf3856ad364e35", StringComparison.OrdinalIgnoreCase) ||
                !SameReference(registeredMessage.ToEntityReference(), message) ||
                registeredMessage.GetAttributeValue<string>("name") != CrmConstants.Messages.Delete ||
                !SameReference(registeredFilter.ToEntityReference(), filter) ||
                !SameReference(registeredFilter.GetAttributeValue<EntityReference>("sdkmessageid"), message) ||
                !SameReference(registeredFilter.GetAttributeValue<EntityReference>("createdby"), platformUser) ||
                !IsLineDeleteFilter(metadata, registeredFilter))
                return false;

            Entity user = metadata.Retrieve(platformUser.LogicalName, platformUser.Id,
                new ColumnSet("isdisabled", "islicensed", "accessmode", "applicationid", "azureactivedirectoryobjectid"));
            return SameReference(user.ToEntityReference(), platformUser) &&
                user.GetAttributeValue<bool?>("isdisabled") == true &&
                user.GetAttributeValue<bool?>("islicensed") == false &&
                user.GetAttributeValue<OptionSetValue>("accessmode")?.Value == 0 &&
                user.GetAttributeValue<Guid>("applicationid") == Guid.Empty &&
                user.GetAttributeValue<Guid>("azureactivedirectoryobjectid") == Guid.Empty;
        }

        private static bool IsLineDeleteFilter(IOrganizationService metadata, Entity filter)
        {
            if (!filter.Attributes.TryGetValue("primaryobjecttypecode", out object entityType))
                return false;
            if (entityType is string logicalName)
                return string.Equals(logicalName, Tables.OpportunityLine, StringComparison.OrdinalIgnoreCase);
            if (!(entityType is int objectTypeCode))
                return false;

            var response = (RetrieveEntityResponse)metadata.Execute(new RetrieveEntityRequest
            {
                LogicalName = Tables.OpportunityLine,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = false
            });
            return response.EntityMetadata?.ObjectTypeCode == objectTypeCode;
        }

        private static void TraceLineDeleteIdentity(ITracingService tracing, string frame, IPluginExecutionContext context,
            Guid expectedCallerServiceUser)
        {
            EntityReference extension = context.OwningExtension;
            tracing?.Trace("EXT12 Delete identity at {0}. Message={1}; Stage={2}; ExpectedCallerServiceUserId={3}; " +
                "UserId={4}; InitiatingUserId={5}; ExtensionTable={6}; ExtensionId={7}; CorrelationId={8}.",
                frame, context.MessageName, context.Stage, expectedCallerServiceUser, context.UserId, context.InitiatingUserId,
                extension?.LogicalName ?? "(absent)", extension?.Id.ToString("D") ?? "(absent)", context.CorrelationId);
        }

        private static bool MatchesCompletedLineAdd(Entity line, EditOpportunityLine.LineCommandData data,
            Entity opportunity, EntityReference currency)
        {
            return line != null && line.Id == data.LineId && line.LogicalName == Tables.OpportunityLine &&
                SameReference(line.GetAttributeValue<EntityReference>(Fields.Product), new EntityReference(Tables.Product, data.ProductId.Value)) &&
                SameReference(line.GetAttributeValue<EntityReference>(Fields.OwnerId), opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId)) &&
                SameReference(line.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit), opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit)) &&
                OpportunityCommand.MatchesCurrency(line, currency) &&
                line.GetAttributeValue<decimal?>(Fields.Quantity) == data.Quantity &&
                line.GetAttributeValue<decimal?>(Fields.DiscountPercent) == data.DiscountPercent;
        }

        private static bool NormalizeLineCreateEchoes(Entity actual, Entity target, Entity opportunity)
        {
            if (actual.Attributes.TryGetValue(Fields.StateCode, out object state) &&
                (!(state is OptionSetValue stateValue) || stateValue.Value != CrmConstants.RecordState.Active))
                return false;

            if (actual.Attributes.TryGetValue(Fields.StatusCode, out object status) &&
                (!(status is OptionSetValue statusValue) || statusValue.Value != ActiveLineStatusReason))
                return false;

            // Compare the authored fields separately from Dataverse's validated Create defaults.
            actual.Attributes.Remove(Fields.StateCode);
            actual.Attributes.Remove(Fields.StatusCode);

            if (actual.Attributes.TryGetValue(Fields.OwningBusinessUnit, out object unit))
            {
                if (!SameReference(unit as EntityReference, opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit)))
                    return false;
                actual.Attributes.Remove(Fields.OwningBusinessUnit);
            }

            if (actual.Attributes.TryGetValue(Fields.TimeZoneRuleVersionNumber, out object value))
            {
                if (!(value is int version) || version < -1)
                    return false;
                actual.Attributes.Remove(Fields.TimeZoneRuleVersionNumber);
                target.Attributes.Remove(Fields.TimeZoneRuleVersionNumber);
            }
            return true;
        }

        private static bool ValidateLineAuditEchoes(Entity target)
        {
            foreach (var field in target.Attributes)
            {
                if (!EntitySnapshotHelper.IsSystemAuditField(field.Key))
                    continue;

                if (string.Equals(field.Key, "createdon", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(field.Key, "modifiedon", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(field.Value is DateTime timestamp) || timestamp == default(DateTime))
                        return false;
                }
                else if (!(field.Value is EntityReference user && user.LogicalName == Tables.SystemUser && user.Id != Guid.Empty) &&
                         !(field.Value == null && field.Key.EndsWith("onbehalfby", StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        }

        private static bool AcceptNativeLineWrite(IPluginExecutionContext context, ITracingService tracing)
        {
            tracing?.Trace("PL02 accepted EXT12 {0} {1}. CorrelationId: {2}",
                context.MessageName, context.PrimaryEntityName, context.CorrelationId);
            return true;
        }
    }
}

