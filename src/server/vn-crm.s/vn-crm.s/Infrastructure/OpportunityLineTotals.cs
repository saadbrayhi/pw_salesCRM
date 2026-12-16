using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;

namespace vn_crm.s.Infrastructure
{
    internal static class OpportunityLineTotals
    {
        public static PricingService.OpportunityAmounts Read(PluginContext plugin, Entity opportunity, EntityReference currency)
        {
            return PricingService.CalculateTotals(ReadAmounts(plugin, opportunity, currency), plugin.Context.CorrelationId);
        }

        private static IEnumerable<PricingService.SavedLine> ReadAmounts(PluginContext plugin, Entity opportunity,
            EntityReference currency)
        {
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference businessUnit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);

            foreach (Entity line in IntegrityReader.ReadOpportunityLineAmounts(plugin, opportunity.Id))
            {
                Money net = line.GetAttributeValue<Money>(Fields.NetAmount);
                decimal? discount = line.GetAttributeValue<decimal?>(Fields.DiscountPercent);
                EntityReference lineOwner = line.GetAttributeValue<EntityReference>(Fields.OwnerId);
                EntityReference lineBusinessUnit = line.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);

                if (net == null || net.Value < 0m || decimal.Round(net.Value, 2) != net.Value ||
                    !discount.HasValue || discount.Value < 0m || discount.Value > 30m ||
                    decimal.Round(discount.Value, 2) != discount.Value ||
                    lineOwner?.Id != owner.Id || lineOwner.LogicalName != owner.LogicalName ||
                    lineBusinessUnit?.Id != businessUnit.Id || !OpportunityCommand.MatchesCurrency(line, currency))
                {
                    throw CrmExeption.Create("CRM009", "The saved Opportunity Line data is inconsistent.",
                        plugin.Context.CorrelationId);
                }

                yield return new PricingService.SavedLine(net.Value, discount.Value);
            }
        }
    }
}
