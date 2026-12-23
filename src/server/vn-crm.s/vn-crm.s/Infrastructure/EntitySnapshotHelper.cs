using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;

namespace vn_crm.s.Infrastructure
{
    internal static class EntitySnapshotHelper
    {
        private static readonly HashSet<string> SystemAuditFields =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "createdby",
                "createdon",
                "createdonbehalfby",
                "modifiedby",
                "modifiedon",
                "modifiedonbehalfby"
            };

        // Standard audit columns exported as read-only for Create and Update.
        public static bool IsSystemAuditField(string field) => SystemAuditFields.Contains(field);

        internal static bool IsPrimaryIdValue(object value, Guid id) =>
            id != Guid.Empty && value is Guid supplied && supplied == id;

        internal static bool MatchesPrimaryIdEcho(IPluginExecutionContext context, Entity target, Entity previous, string primaryId)
        {
            return target.LogicalName == context.PrimaryEntityName && previous.LogicalName == target.LogicalName &&
                previous.Id == target.Id && (context.PrimaryEntityId == Guid.Empty || context.PrimaryEntityId == target.Id) &&
                target.Attributes.TryGetValue(primaryId, out object value) && IsPrimaryIdValue(value, target.Id) &&
                (!previous.Attributes.TryGetValue(primaryId, out object saved) || IsPrimaryIdValue(saved, previous.Id));
        }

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