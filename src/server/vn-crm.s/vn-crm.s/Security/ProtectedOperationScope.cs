using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.Security
{
    internal static class ProtectedOperationScope
    {
        private const string ParentSequenceScopeKey ="VN.Internal.OpportunitySequenceUpdate"; // custom id 
        private const string CommandSequenceAttribute ="vn_commandsequence";
        private const int MainOperationStage = 30;
        private const int PreOperationStage = 20;
        private static bool IsRecognizedOpportunityCommand(IPluginExecutionContext context, Guid opportunityId)
        {
            if (context == null || context.Stage != MainOperationStage ||
                context.Mode != 0 || !context.IsInTransaction) return false;

            if (!context.InputParameters.Contains("Target") ||
                !(context.InputParameters["Target"] is EntityReference target)) return false;
            
            if (target.LogicalName != CrmConstants.Tables.Opportunity || target.Id != opportunityId)
            {
                return false;
            }

            if (context.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
            {
                if (!context.InputParameters.Contains("Command")) 
                {
                    return false;
                }
                string command = context.InputParameters["Command"] as string;
                return command == "Advance" || command == "Won" || command == "Lost";
            }

            if (context.MessageName == CrmConstants.CustomApis.EditOpportunityLine)
            {
                if (!context.InputParameters.Contains("Operation")) return false;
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
                   target.Contains(CommandSequenceAttribute) &&
                   target[CommandSequenceAttribute] is int sequence &&
                   sequence > 0;
        }
        // Invoke only after EXT04 has authorized the complete business operation.
        public static void ExecuteOpportunitySequenceUpdate(PluginContext plugin, UpdateRequest request)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity target = request.Target;

            if (!IsSequenceOnlyUpdate(target) ||
                !IsRecognizedOpportunityCommand(context, target.Id) ||
                context.UserId != context.InitiatingUserId ||
                request.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                string.IsNullOrWhiteSpace(target.RowVersion) ||
                context.SharedVariables.Contains(ParentSequenceScopeKey))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Unauthorized Opportunity sequence operation.",
                    context.CorrelationId);
            }
            int nextSequence = target.GetAttributeValue<int>(CommandSequenceAttribute);

            // Expose only this specific nested mutation to the table guard.
            context.SharedVariables.Add(ParentSequenceScopeKey, nextSequence);

            try
            {
                plugin.Service.Execute(request);
            }
            finally
            {
                context.SharedVariables.Remove(ParentSequenceScopeKey);
            }
        }
        public static bool IsAuthorizedOpportunitySequenceUpdate(IPluginExecutionContext context)
        {
            if (context.Stage != PreOperationStage || context.Mode != 0 ||
                !context.IsInTransaction || context.MessageName != "Update" ||
                context.PrimaryEntityName != CrmConstants.Tables.Opportunity)
            {
                return false;
            }
            if (!context.InputParameters.Contains("Target") ||
                !(context.InputParameters["Target"] is Entity target))
            {
                return false;
            }

            if (!IsSequenceOnlyUpdate(target))
            {
                return false;
            }

            IPluginExecutionContext rootContext = context.ParentContext;

            if (!IsRecognizedOpportunityCommand(rootContext, target.Id))
            {
                return false;
            }

            if (rootContext.InitiatingUserId != context.InitiatingUserId ||
                rootContext.UserId != context.UserId ||
                rootContext.UserId != rootContext.InitiatingUserId ||
                rootContext.CorrelationId != context.CorrelationId)
            {
                return false;
            }

            if (!rootContext.SharedVariables.Contains(ParentSequenceScopeKey) ||
                !(rootContext.SharedVariables[ParentSequenceScopeKey] is int authorizedSequence))
            {
                return false;
            }
            return target.GetAttributeValue<int>(CommandSequenceAttribute) == authorizedSequence;
        }
    }
}