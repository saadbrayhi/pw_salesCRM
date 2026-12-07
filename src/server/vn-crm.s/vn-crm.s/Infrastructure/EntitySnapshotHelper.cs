using System;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;

namespace vn_crm.s.Infrastructure
{
    internal static class EntitySnapshotHelper
    {
        public const string PreImageAlias = "PreImage";
        public static Entity RequirePreImage(IPluginExecutionContext context)
        {
            if (!context.PreEntityImages.Contains(PreImageAlias))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The required record pre-image is unavailable.",
                    context.CorrelationId);
            }
            return context.PreEntityImages[PreImageAlias];
        }
        public static Entity MergeAttributes(Entity preImage, Entity target)
        {
            Entity effectiveRecord = new Entity(
                target.LogicalName,
                target.Id);

            foreach (var attribute in preImage.Attributes)
            {
                effectiveRecord[attribute.Key] = attribute.Value;
            }
            // Submitted values override previous values, including explicit nulls.
            foreach (var attribute in target.Attributes)
            {
                effectiveRecord[attribute.Key] = attribute.Value;
            }
            return effectiveRecord;
        }
        public static bool HasLookupChanged(Entity previousRecord, Entity effectiveRecord, string attributeName)
        {
            EntityReference previousReference = previousRecord.GetAttributeValue<EntityReference>(attributeName);
            EntityReference currentReference = effectiveRecord.GetAttributeValue<EntityReference>(attributeName);

            if (previousReference == null && currentReference == null)
                return false;

            if (previousReference == null || currentReference == null)
                return true;

            return previousReference.Id != currentReference.Id ||
                   previousReference.LogicalName != currentReference.LogicalName;
        }
    }
}