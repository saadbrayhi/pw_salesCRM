using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Security;

namespace vn_crm.s.Infrastructure
{
    internal static class OpportunityProcessService
    {
        public static void CreateInitialInstance(PluginContext plugin, EntityReference opportunity)
        {
            TransactionCoordinator.EnsureTransaction(plugin.Context);

            CallerAuthorization.RequireRecordAccess(
                plugin, opportunity,
                AccessRights.ReadAccess | AccessRights.WriteAccess);

            Guid writerId = CrmConfiguration.ReadRequiredGuid(
                plugin, CrmConfiguration.InternalWriterId);

            IOrganizationService writerService = GetInternalWriterService(plugin, writerId);

            Entity process = RetrieveActiveProcess(plugin, writerService);

            Entity qualifyStage = RetrieveQualifyStage(plugin, writerService, process.Id);

            EntityCollection existingInstances = RetrieveInstances(writerService, opportunity.Id);

            if (existingInstances.Entities.Count != 0)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "An unexpected Opportunity process instance already exists.",
                    plugin.Context.CorrelationId);
            }

            Entity instance = new Entity(CrmConstants.Tables.OpportunityBpf)
            {
                Id = Guid.NewGuid(),

                [CrmConstants.Fields.BpfOpportunity] = opportunity,

                [CrmConstants.Fields.ActiveStageId] =
                    qualifyStage.ToEntityReference(),

                [CrmConstants.Fields.TraversedPath] =
                    qualifyStage.Id.ToString("D")
            };

            ProtectedOperationScope.CreateQualificationBpf(
                plugin, instance, opportunity, writerId);

            VerifyInitialInstance(
                plugin, writerService, opportunity.Id, instance.Id, qualifyStage.Id);
        }

        public static void AdvanceInstance(PluginContext plugin, Guid opportunityId, int currentStage, int nextStage)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            OpportunityRules.ValidateTransition(currentStage, nextStage, correlationId);
            Guid writerId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId);
            IOrganizationService writer = GetInternalWriterService(plugin, writerId);

            EntityCollection instances = RetrieveInstances(writer, opportunityId);
            if (instances.Entities.Count != 1)
                throw CrmExeption.Create("CRM006", "The Opportunity must have exactly one process instance.", correlationId);

            Entity instance = instances.Entities[0];
            RetrieveActivePathResponse response = (RetrieveActivePathResponse)writer.Execute(
                new RetrieveActivePathRequest { ProcessInstanceId = instance.Id });
            var stages = response.ProcessStages.Entities;
            string[] names = { CrmConstants.BusinessProcess.QualifyStageName, "Develop", "Propose", "Close" };
            if (stages.Count != names.Length)
                throw CrmExeption.Create("CRM006", "The active Opportunity process path is inconsistent.", correlationId);

            Entity process = RetrieveActiveProcess(plugin, writer);
            for (int index = 0; index < names.Length; index++)
            {
                Entity stage = stages[index];
                if (stage.GetAttributeValue<string>(CrmConstants.Fields.StageName) != names[index])
                    throw CrmExeption.Create("CRM006", "The active Opportunity process stage order is inconsistent.", correlationId);

                Entity definition = writer.Retrieve(CrmConstants.Tables.ProcessStage, stage.Id,
                    new ColumnSet(CrmConstants.Fields.ProcessId));
                if (definition.GetAttributeValue<EntityReference>(CrmConstants.Fields.ProcessId)?.Id != process.Id)
                    throw CrmExeption.Create("CRM006", "The instance belongs to a different Opportunity process.", correlationId);
            }

            int currentIndex = currentStage - CrmConstants.OpportunityStage.Qualify;
            EntityReference activeStage = instance.GetAttributeValue<EntityReference>(CrmConstants.Fields.ActiveStageId);
            string[] path = instance.GetAttributeValue<string>(CrmConstants.Fields.TraversedPath)?.Split(',');
            if (activeStage?.LogicalName != CrmConstants.Tables.ProcessStage || activeStage.Id != stages[currentIndex].Id ||
                path == null || path.Length != currentIndex + 1)
                throw CrmExeption.Create("CRM006", "The Opportunity process does not mirror its business stage.", correlationId);

            for (int index = 0; index < path.Length; index++)
            {
                if (!Guid.TryParse(path[index], out Guid previousStage) || previousStage != stages[index].Id)
                    throw CrmExeption.Create("CRM006", "The Opportunity process history is inconsistent.", correlationId);
            }

            Entity next = stages[currentIndex + 1];
            Entity update = new Entity(instance.LogicalName, instance.Id)
            {
                [CrmConstants.Fields.ActiveStageId] = next.ToEntityReference(),
                [CrmConstants.Fields.TraversedPath] = string.Join(",", path) + "," + next.Id.ToString("D")
            };
            ProtectedOperationScope.WriteOpportunityChange(plugin, opportunityId, update, writerId);
        }

        internal static IOrganizationService GetInternalWriterService(PluginContext plugin, Guid writerId)
        {
            Guid workerId = CrmConfiguration.ReadRequiredGuid(
                plugin, CrmConfiguration.AutomationWorkerId);

            Guid readerId = CrmConfiguration.ReadRequiredGuid(
                plugin, CrmConfiguration.IntegrityReaderId);

            if (writerId == plugin.Context.InitiatingUserId ||
                writerId == workerId || writerId == readerId)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The internal writer configuration is invalid.",
                    plugin.Context.CorrelationId);
            }

            IOrganizationService writerService =
                plugin.ServiceFactory.CreateOrganizationService(writerId);

            Entity writer = writerService.Retrieve(
                CrmConstants.Tables.SystemUser,
                writerId,
                new ColumnSet(CrmConstants.Fields.IsDisabled));

            if (!writer.Contains(CrmConstants.Fields.IsDisabled) ||
                writer.GetAttributeValue<bool>(CrmConstants.Fields.IsDisabled))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The internal writer is unavailable.",
                    plugin.Context.CorrelationId);
            }

            return writerService;
        }

        private static Entity RetrieveActiveProcess(PluginContext plugin, IOrganizationService service)
        {
            QueryExpression query = new QueryExpression(CrmConstants.Tables.Workflow)
            {
                ColumnSet = new ColumnSet(CrmConstants.Fields.UniqueName),
                TopCount = 2
            };

            query.Criteria.AddCondition(
                CrmConstants.Fields.UniqueName,
                ConditionOperator.Equal,
                CrmConstants.Tables.OpportunityBpf);

            query.Criteria.AddCondition(
                CrmConstants.Fields.Category,
                ConditionOperator.Equal,
                CrmConstants.BusinessProcess.Category);

            query.Criteria.AddCondition(
                CrmConstants.Fields.StateCode,
                ConditionOperator.Equal,
                CrmConstants.BusinessProcess.Activated);

            EntityCollection processes = service.RetrieveMultiple(query);

            if (processes.Entities.Count != 1)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Exactly one active Opportunity process definition is required.",
                    plugin.Context.CorrelationId);
            }

            return processes.Entities[0];
        }

        private static Entity RetrieveQualifyStage(PluginContext plugin, IOrganizationService service, Guid processId)
        {
            QueryExpression query = new QueryExpression(CrmConstants.Tables.ProcessStage)
            {
                ColumnSet = new ColumnSet(CrmConstants.Fields.StageName),
                TopCount = 2
            };

            query.Criteria.AddCondition(
                CrmConstants.Fields.ProcessId,
                ConditionOperator.Equal,
                processId);

            query.Criteria.AddCondition(
                CrmConstants.Fields.StageName,
                ConditionOperator.Equal,
                CrmConstants.BusinessProcess.QualifyStageName);

            EntityCollection stages = service.RetrieveMultiple(query);

            if (stages.Entities.Count != 1)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initial Qualify process stage is unavailable or ambiguous.",
                    plugin.Context.CorrelationId);
            }

            return stages.Entities[0];
        }

        private static EntityCollection RetrieveInstances(IOrganizationService service, Guid opportunityId)
        {
            QueryExpression query = new QueryExpression(CrmConstants.Tables.OpportunityBpf)
            {
                ColumnSet = new ColumnSet(
                    CrmConstants.Fields.ActiveStageId,
                    CrmConstants.Fields.TraversedPath),

                TopCount = 2
            };

            query.Criteria.AddCondition(
                CrmConstants.Fields.BpfOpportunity,
                ConditionOperator.Equal,
                opportunityId);

            return service.RetrieveMultiple(query);
        }

        private static void VerifyInitialInstance(PluginContext plugin, IOrganizationService service,
            Guid opportunityId, Guid instanceId, Guid stageId)
        {
            EntityCollection instances = RetrieveInstances(service, opportunityId);

            if (instances.Entities.Count != 1 ||
                instances.Entities[0].Id != instanceId)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The Opportunity must have exactly one process instance.",
                    plugin.Context.CorrelationId);
            }

            Entity instance = instances.Entities[0];

            EntityReference activeStage =
                instance.GetAttributeValue<EntityReference>(CrmConstants.Fields.ActiveStageId);

            string traversedPath =
                instance.GetAttributeValue<string>(CrmConstants.Fields.TraversedPath);

            if (activeStage == null ||
                activeStage.LogicalName != CrmConstants.Tables.ProcessStage ||
                activeStage.Id != stageId ||
                !Guid.TryParse(traversedPath, out Guid traversedStageId) ||
                traversedStageId != stageId)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initial Opportunity process stage is inconsistent.",
                    plugin.Context.CorrelationId);
            }
        }
    }
}