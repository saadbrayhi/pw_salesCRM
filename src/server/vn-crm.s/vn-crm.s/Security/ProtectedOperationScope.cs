using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private const string ParentSequenceScopeKey = "VN.Internal.OpportunitySequenceUpdate";
        private const string QualificationScopeKey = "VN.Internal.QualificationWrite";
        private const string QualificationWriterKey = "VN.Internal.QualificationWriter";
        private const string QualificationMessageKey = "VN.Internal.QualificationMessage";
        private const string QualifiedOpportunityKey = "VN.Internal.QualifiedOpportunity";
        private static readonly HashSet<string> QualificationOpportunityFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.Name, Fields.Account, Fields.PrimaryContact, Fields.OriginatingLead, Fields.OwnerId,
            Fields.TransactionCurrencyId, Fields.StateCode, Fields.StatusCode, Fields.Stage, Fields.Probability,
            Fields.ExpectedCloseDate, Fields.Total, Fields.MaxDiscount, Fields.CommandSequence, Fields.LastProgressOn,
            Fields.StageEnteredOn, Fields.Need, Fields.NextStep, Fields.NextFollowUpDate, Fields.Budget,
            Fields.BuyingTargetDate, Fields.ProcessId
        };

        private static readonly HashSet<string> QualificationLeadFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.Account, Fields.Contact, Fields.Opportunity, Fields.QualifiedOn, Fields.StateCode, Fields.StatusCode
        };

        private static readonly HashSet<string> QualificationBpfFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.BpfOpportunity, Fields.ActiveStageId, Fields.TraversedPath
        };

        private static bool IsValidRoot(IPluginExecutionContext context)
        {
            return context != null &&
                   context.Stage == CrmConstants.Pipeline.MainOperation &&
                   context.Mode == CrmConstants.Pipeline.Synchronous &&
                   context.IsInTransaction &&
                   context.UserId != Guid.Empty &&
                   context.UserId == context.InitiatingUserId;
        }

        private static bool IsRecognizedOpportunityCommand(IPluginExecutionContext context, Guid opportunityId)
        {
            if (!IsValidRoot(context))
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference target))
                return false;

            if (target.LogicalName != CrmConstants.Tables.Opportunity || target.Id != opportunityId)
                return false;

            if (context.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
            {
                if (!context.InputParameters.Contains("Command"))
                    return false;

                string command = context.InputParameters["Command"] as string;

                return command == "Advance" || command == "Won" || command == "Lost";
            }

            if (context.MessageName == CrmConstants.CustomApis.EditOpportunityLine)
            {
                if (!context.InputParameters.Contains("Operation"))
                    return false;

                string operation = context.InputParameters["Operation"] as string;

                return operation == "Add" || operation == "Remove";
            }

            return false;
        }

        private static bool IsSequenceOnlyUpdate(Entity target)
        {
            return target != null &&
                   target.LogicalName == CrmConstants.Tables.Opportunity &&
                   target.Id != Guid.Empty &&
                   target.Attributes.Count == 1 &&
                   target.Contains(CrmConstants.Fields.CommandSequence) &&
                   target[CrmConstants.Fields.CommandSequence] is int sequence &&
                   sequence > 0;
        }

        public static void ExecuteOpportunitySequenceUpdate(PluginContext plugin, UpdateRequest request)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity target = request.Target;

            if (!IsSequenceOnlyUpdate(target) ||
                !IsRecognizedOpportunityCommand(context, target.Id) ||
                request.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                string.IsNullOrWhiteSpace(target.RowVersion) ||
                context.SharedVariables.Contains(ParentSequenceScopeKey) ||
                context.SharedVariables.Contains(LatchedOpportunityKey))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Unauthorized Opportunity sequence operation.",
                    context.CorrelationId);
            }

            int nextSequence = target.GetAttributeValue<int>(CrmConstants.Fields.CommandSequence);

            context.SharedVariables.Add(ParentSequenceScopeKey, nextSequence);

            try
            {
                plugin.Service.Execute(request);
                context.SharedVariables.Add(LatchedOpportunityKey, target.Id);
            }
            finally
            {
                context.SharedVariables.Remove(ParentSequenceScopeKey);
            }
        }

        public static bool IsAuthorizedOpportunitySequenceUpdate(IPluginExecutionContext context)
        {
            if (!IsValidNestedOperation(context) ||
                context.MessageName != CrmConstants.Messages.Update ||
                context.PrimaryEntityName != CrmConstants.Tables.Opportunity)
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is Entity target))
                return false;

            if (!IsSequenceOnlyUpdate(target))
                return false;

            IPluginExecutionContext root = context.ParentContext;

            if (!IsRecognizedOpportunityCommand(root, target.Id) || root.UserId != context.UserId)
                return false;

            if (!root.SharedVariables.Contains(ParentSequenceScopeKey) ||
                !(root.SharedVariables[ParentSequenceScopeKey] is int authorizedSequence))
                return false;

            return target.GetAttributeValue<int>(CrmConstants.Fields.CommandSequence) == authorizedSequence;
        }

        private static bool IsQualificationRoot(IPluginExecutionContext context, out EntityReference lead)
        {
            lead = null;

            if (!IsValidRoot(context) || context.MessageName != CrmConstants.CustomApis.QualifyLead)
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference target))
                return false;

            if (target.LogicalName != CrmConstants.Tables.Lead || target.Id == Guid.Empty)
                return false;

            lead = target;
            return true;
        }

        private static bool IsValidNestedOperation(IPluginExecutionContext context)
        {
            if (context == null ||
                context.Stage != CrmConstants.Pipeline.PreOperation ||
                context.Mode != CrmConstants.Pipeline.Synchronous ||
                !context.IsInTransaction)
                return false;

            IPluginExecutionContext root = context.ParentContext;

            return root != null &&
                   root.InitiatingUserId == context.InitiatingUserId &&
                   root.CorrelationId == context.CorrelationId;
        }

        private static bool SameReference(EntityReference first, EntityReference second)
        {
            return first != null &&
                   second != null &&
                   first.Id != Guid.Empty &&
                   first.Id == second.Id &&
                   first.LogicalName == second.LogicalName;
        }

        private static bool SameValue(object first, object second)
        {
            if (first is EntityReference firstReference && second is EntityReference secondReference)
                return SameReference(firstReference, secondReference);

            if (first is OptionSetValue firstChoice && second is OptionSetValue secondChoice)
                return firstChoice.Value == secondChoice.Value;

            if (first is Money firstMoney && second is Money secondMoney)
                return firstMoney.Value == secondMoney.Value;

            return Equals(first, second);
        }

        private static Entity CopyPayload(Entity target)
        {
            Entity snapshot = new Entity(target.LogicalName, target.Id)
            {
                RowVersion = target.RowVersion
            };

            foreach (var attribute in target.Attributes)
                snapshot[attribute.Key] = attribute.Value;

            return snapshot;
        }

        private static void BeginQualificationWrite(PluginContext plugin, Entity target, string message, Guid writerId)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out _) ||
                target == null || target.Id == Guid.Empty ||
                !HasQualificationFields(target, message) ||
                writerId == Guid.Empty ||
                context.SharedVariables.Contains(QualificationScopeKey))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid protected qualification operation.",
                    context.CorrelationId);
            }

            context.SharedVariables.Add(QualificationScopeKey, CopyPayload(target));
            context.SharedVariables.Add(QualificationMessageKey, message);
            context.SharedVariables.Add(QualificationWriterKey, writerId);
        }

        private static bool HasQualificationFields(Entity target, string message, bool allowLeadSubset = false)
        {
            HashSet<string> fields;
            if (message == CrmConstants.Messages.Create && target.LogicalName == CrmConstants.Tables.Opportunity)
            {
                fields = QualificationOpportunityFields;
            }
            else if (message == CrmConstants.Messages.Create && target.LogicalName == CrmConstants.Tables.OpportunityBpf)
            {
                fields = QualificationBpfFields;
                if (target.Attributes.Count != fields.Count)
                    return false;
            }
            else if (message == CrmConstants.Messages.Update && target.LogicalName == CrmConstants.Tables.Lead)
            {
                fields = QualificationLeadFields;
                // Dataverse can dispatch state/status separately from the other Lead attributes.
                if (!allowLeadSubset && target.Attributes.Count != fields.Count)
                    return false;
            }
            else
            {
                return false;
            }

            foreach (string field in target.Attributes.Keys)
            {
                if (!fields.Contains(field))
                    return false;
            }

            return target.Attributes.Count != 0;
        }

        private static void EndQualificationWrite(IPluginExecutionContext context)
        {
            context.SharedVariables.Remove(QualificationScopeKey);
            context.SharedVariables.Remove(QualificationMessageKey);
            context.SharedVariables.Remove(QualificationWriterKey);
        }

        public static EntityReference CreateQualifiedOpportunity(PluginContext plugin, Entity opportunity)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out EntityReference lead) ||
                opportunity == null ||
                opportunity.LogicalName != CrmConstants.Tables.Opportunity ||
                !SameReference(opportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.OriginatingLead), lead) ||
                context.SharedVariables.Contains(QualifiedOpportunityKey))
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "Unauthorized Opportunity creation.",
                    context.CorrelationId);
            }

            BeginQualificationWrite(plugin, opportunity, CrmConstants.Messages.Create, context.InitiatingUserId);

            try
            {
                Guid opportunityId = plugin.Service.Create(opportunity);

                if (opportunityId != opportunity.Id)
                {
                    throw CrmExeption.Create(
                        "CRM006",
                        "The created Opportunity identity is inconsistent.",
                        context.CorrelationId);
                }

                EntityReference result = new EntityReference(CrmConstants.Tables.Opportunity, opportunityId);

                context.SharedVariables.Add(QualifiedOpportunityKey, result);

                return result;
            }
            finally
            {
                EndQualificationWrite(context);
            }
        }

        public static void CreateQualificationBpf(PluginContext plugin, Entity instance, EntityReference opportunity, Guid writerId)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out _) ||
                instance == null ||
                instance.LogicalName != CrmConstants.Tables.OpportunityBpf ||
                !context.SharedVariables.Contains(QualifiedOpportunityKey) ||
                !(context.SharedVariables[QualifiedOpportunityKey] is EntityReference createdOpportunity) ||
                !SameReference(createdOpportunity, opportunity) ||
                !SameReference(instance.GetAttributeValue<EntityReference>(CrmConstants.Fields.BpfOpportunity), opportunity) ||
                writerId == context.InitiatingUserId ||
                writerId != CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Unauthorized BPF creation.",
                    context.CorrelationId);
            }

            IOrganizationService writerService = plugin.ServiceFactory.CreateOrganizationService(writerId);

            BeginQualificationWrite(plugin, instance, CrmConstants.Messages.Create, writerId);

            try
            {
                Guid createdId = writerService.Create(instance);

                if (createdId != instance.Id)
                {
                    throw CrmExeption.Create(
                        "CRM006",
                        "The BPF instance identity is inconsistent.",
                        context.CorrelationId);
                }
            }
            finally
            {
                EndQualificationWrite(context);
            }
        }

        public static void CompleteLeadQualification(PluginContext plugin, Entity update)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out EntityReference lead) ||
                update == null ||
                update.LogicalName != CrmConstants.Tables.Lead ||
                update.Id != lead.Id ||
                string.IsNullOrWhiteSpace(update.RowVersion) ||
                !context.SharedVariables.Contains(QualifiedOpportunityKey) ||
                !(context.SharedVariables[QualifiedOpportunityKey] is EntityReference opportunity) ||
                !SameReference(update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Opportunity), opportunity) ||
                update.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value != CrmConstants.RecordState.Inactive ||
                update.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StatusCode)?.Value != CrmConstants.LeadStatus.Qualified)
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "Unauthorized Lead qualification update.",
                    context.CorrelationId);
            }

            Entity savedOpportunity = plugin.Service.Retrieve(
                opportunity.LogicalName,
                opportunity.Id,
                new ColumnSet(
                    CrmConstants.Fields.OriginatingLead,
                    CrmConstants.Fields.Account,
                    CrmConstants.Fields.PrimaryContact));

            if (!SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.OriginatingLead), lead) ||
                !SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account), update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account)) ||
                !SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.PrimaryContact), update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Contact)))
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "The qualification result links are inconsistent.",
                    context.CorrelationId);
            }

            UpdateRequest request = new UpdateRequest
            {
                Target = update,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            };

            BeginQualificationWrite(plugin, update, CrmConstants.Messages.Update, context.InitiatingUserId);

            try
            {
                plugin.Service.Execute(request);
            }
            finally
            {
                EndQualificationWrite(context);
                context.SharedVariables.Remove(QualifiedOpportunityKey);
            }
        }

        public static bool IsAuthorizedQualificationWrite(IPluginExecutionContext context)
        {
            if (!IsValidNestedOperation(context))
                return false;

            IPluginExecutionContext root = context.ParentContext;

            if (!IsQualificationRoot(root, out EntityReference lead))
                return false;

            if (!root.SharedVariables.Contains(QualificationScopeKey) ||
                !(root.SharedVariables[QualificationScopeKey] is Entity authorizedPayload) ||
                !root.SharedVariables.Contains(QualificationWriterKey) ||
                !(root.SharedVariables[QualificationWriterKey] is Guid writerId) ||
                !root.SharedVariables.Contains(QualificationMessageKey) ||
                !(root.SharedVariables[QualificationMessageKey] is string message))
                return false;

            if (writerId != context.UserId || message != context.MessageName)
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is Entity target))
                return false;

            if (target.Id != authorizedPayload.Id ||
                target.LogicalName != authorizedPayload.LogicalName ||
                target.LogicalName != context.PrimaryEntityName ||
                !HasQualificationFields(authorizedPayload, message) ||
                !HasQualificationFields(target, message, allowLeadSubset: true))
                return false;

            if (target.LogicalName == CrmConstants.Tables.Opportunity)
            {
                if (message != CrmConstants.Messages.Create ||
                    writerId != root.InitiatingUserId ||
                    !SameReference(target.GetAttributeValue<EntityReference>(CrmConstants.Fields.OriginatingLead), lead))
                    return false;
            }
            else if (target.LogicalName == CrmConstants.Tables.Lead)
            {
                if (message != CrmConstants.Messages.Update ||
                    writerId != root.InitiatingUserId ||
                    target.Id != lead.Id)
                    return false;
            }
            else if (target.LogicalName == CrmConstants.Tables.OpportunityBpf)
            {
                if (message != CrmConstants.Messages.Create ||
                    writerId == root.InitiatingUserId ||
                    !root.SharedVariables.Contains(QualifiedOpportunityKey) ||
                    !(root.SharedVariables[QualifiedOpportunityKey] is EntityReference opportunity) ||
                    !SameReference(target.GetAttributeValue<EntityReference>(CrmConstants.Fields.BpfOpportunity), opportunity))
                    return false;
            }
            else
            {
                return false;
            }

            foreach (var attribute in target.Attributes)
            {
                if (!authorizedPayload.Attributes.TryGetValue(attribute.Key, out object expectedValue) ||
                    !SameValue(attribute.Value, expectedValue))
                    return false;
            }

            // Lead Update may be split into ordinary and state/status attributes.
            return target.LogicalName == CrmConstants.Tables.Lead ||
                   target.Attributes.Count == authorizedPayload.Attributes.Count;
        }
    }
}