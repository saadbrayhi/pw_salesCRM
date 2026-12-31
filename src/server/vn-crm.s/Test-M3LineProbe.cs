using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

public sealed class NativeLineProbe : IServiceProvider, IOrganizationServiceFactory, ITracingService
{
    public RemoteExecutionContext Root;
    public IPlugin Guard;
    public readonly Dictionary<Guid, Entity> Rows = new Dictionary<Guid, Entity>();
    public readonly Dictionary<string, Guid> Configuration = new Dictionary<string, Guid>();
    public readonly List<string> Writes = new List<string>();
    public readonly List<string> Traces = new List<string>();
    public bool HasRole = true;
    public bool SalesAdmin;
    public Guid ApprovalManager;
    public bool ManagerRead = true;
    public bool ManagerRole = true;
    public bool ParentWrite = true;
    public bool ParentAppendTo = true;
    private bool IsApprovalCommand { get { return Root.MessageName == "vn_ManageDealApproval"; } }
    public bool ProductRead = true;
    public bool ProductAppendTo = true;
    public PrivilegeDepth ProductDepth = PrivilegeDepth.Global;
    public bool ProjectApprovalWriter;
    public bool CompetingStep;
    public bool DropProgress;
    public bool ConcurrencyRace;
    public string RejectAt;
    public Guid DeleteContextUser;
    public readonly Guid DeleteSystemUser = Guid.NewGuid();
    public const int LineObjectTypeCode = 10009;
    public EntityReference DeleteApiExtension;
    public bool DeleteAccessDenied;
    public readonly Guid DeleteStepId = Guid.NewGuid();
    public readonly Guid DeleteWrapperStepId = Guid.NewGuid();
    public bool LiveCreateShape;
    public string OmitCreateDefault;
    public readonly AttributeCollection CreateEchoOverrides = new AttributeCollection();
    public int UnsupportedProductAccess;
    public int ProductPrivilegeChecks;
    private RemoteExecutionContext context;

    private Guid Caller { get { return Root.InitiatingUserId; } }
    private Guid Writer { get { return Configuration["vn_InternalWriterId"]; } }
    private Guid Reader { get { return Configuration["vn_IntegrityReaderId"]; } }
    private static readonly PrivilegeType[] LinePrivileges =
    {
        PrivilegeType.Read, PrivilegeType.Write, PrivilegeType.Create, PrivilegeType.Delete, PrivilegeType.Append, PrivilegeType.Assign
    };

    public object GetService(Type type)
    {
        if (type == typeof(IPluginExecutionContext)) return context;
        if (type == typeof(IOrganizationServiceFactory) || type == typeof(ITracingService)) return this;
        return null;
    }

    public IOrganizationService CreateOrganizationService(Guid? userId)
    {
        if (userId != Caller && userId != Writer && userId != Reader && userId != DeleteSystemUser)
            throw new InvalidOperationException("Unexpected service identity.");
        return new Service(this, userId.Value);
    }

    public void Trace(string format, params object[] args) { Traces.Add(string.Format(format, args)); }

    public void Run(IPlugin handler)
    {
        var before = Rows.ToDictionary(row => row.Key, row => Copy(row.Value));
        context = Root;
        Writes.Clear();
        Root.SharedVariables.Clear();
        Root.OutputParameters.Clear();
        try { handler.Execute(this); }
        catch
        {
            Rows.Clear();
            foreach (var row in before) Rows.Add(row.Key, row.Value);
            throw;
        }
        finally { context = Root; }
    }

    public void CheckDirect(string message, Entity target) { CheckDirect(message, target, false); }

    public void CheckDirect(string message, Entity target, bool asWriter)
    {
        Guid actor = asWriter ? Writer : Caller;
        context = Frame(message, target.ToEntityReference(), actor, actor, 20);
        context.InputParameters["Target"] = message == "Delete" ? (object)target.ToEntityReference() : target;
        Entity previous;
        if (Rows.TryGetValue(target.Id, out previous)) context.PreEntityImages["PreImage"] = Copy(previous);
        try { Guard.Execute(this); }
        finally { context = Root; }
    }

    private void Dispatch(string message, Entity target, Guid actor, UpdateRequest conditional)
    {
        bool approval = target.LogicalName == "vn_approvalrequest";
        bool pointer = IsApprovalCommand && target.LogicalName == "vn_opportunity" && conditional == null;
        bool internalWrite = approval || pointer;
        if (actor != (internalWrite ? Writer : Caller))
            throw new InvalidOperationException("SDK write used the wrong service.");

        string phase = conditional != null ? "Latch" : approval ? "Request" : pointer ? "Pointer" :
            target.LogicalName == "vn_opportunity" ? "Aggregate" : message;

        Entity saved;
        Rows.TryGetValue(target.Id, out saved);
        Entity actual = Copy(target);
        if (message != "Delete")
        {
            actual[target.LogicalName + "id"] = target.Id;
            actual["modifiedby"] = new EntityReference("systemuser", actor);
            actual["modifiedon"] = DateTime.UtcNow;
            actual["modifiedonbehalfby"] = null;
        }
        if (message == "Create")
        {
            actual["createdby"] = new EntityReference("systemuser", actor);
            actual["createdon"] = DateTime.UtcNow;
            actual["owningbusinessunit"] = Rows[Root.PrimaryEntityId]["owningbusinessunit"];
            if (LiveCreateShape)
            {
                if (OmitCreateDefault != "statecode") actual["statecode"] = new OptionSetValue(0);
                if (OmitCreateDefault != "statuscode") actual["statuscode"] = new OptionSetValue(1);
            }
            else
            {
                actual["timezoneruleversionnumber"] = -1;
            }
            foreach (var field in CreateEchoOverrides) actual[field.Key] = field.Value;
        }

        Guid initiator = internalWrite && ProjectApprovalWriter ? Writer : Caller;
        var api = Frame(Root.MessageName, (EntityReference)Root.InputParameters["Target"], Caller, initiator, 30);
        api.OwningExtension = message == "Delete" && DeleteApiExtension != null ? DeleteApiExtension : Root.OwningExtension;
        foreach (var argument in Root.InputParameters) api.InputParameters[argument.Key] = argument.Value;

        Guid executionUser = message == "Delete" && DeleteContextUser != Guid.Empty ? DeleteContextUser : actor;
        var wrapper = Frame(message, target.ToEntityReference(), executionUser, initiator, 30);
        var child = Frame(message, target.ToEntityReference(), executionUser, initiator, 20);
        if (message == "Delete")
        {
            wrapper.OwningExtension = new EntityReference("sdkmessageprocessingstep", DeleteWrapperStepId);
            child.OwningExtension = new EntityReference("sdkmessageprocessingstep", DeleteStepId);
        }
        wrapper.ParentContext = api;
        child.ParentContext = wrapper;
        object payload = message == "Delete" ? (object)target.ToEntityReference() : actual;
        child.InputParameters["Target"] = payload;
        wrapper.InputParameters["Target"] = payload;
        if (conditional != null)
        {
            wrapper.InputParameters["ConcurrencyBehavior"] = conditional.ConcurrencyBehavior;
            child.InputParameters["ConcurrencyBehavior"] = (int)conditional.ConcurrencyBehavior;
        }
        if (saved != null)
        {
            Entity previous;
            if (message == "Delete")
            {
                previous = new Entity(saved.LogicalName, saved.Id);
                previous["vn_opportunity"] = saved["vn_opportunity"];
            }
            else
            {
                previous = Copy(saved);
            }
            child.PreEntityImages["PreImage"] = previous;
        }

        if (RejectAt == phase + ":field") actual["vn_unexpected"] = 1;
        if (RejectAt == phase + ":statecode") actual["statecode"] = new OptionSetValue(0);
        if (RejectAt == phase + ":statuscode") actual["statuscode"] = new OptionSetValue(1);
        if (RejectAt == phase + ":id") actual[target.LogicalName + "id"] = Guid.NewGuid();
        if (RejectAt == phase + ":audit") actual["modifiedon"] = "malformed";
        if (RejectAt == phase + ":root") api.OwningExtension = null;
        if (RejectAt == phase + ":root-parent") api.PrimaryEntityId = Guid.NewGuid();
        if (RejectAt == phase + ":writer") child.UserId = Reader;
        if (RejectAt == phase + ":correlation") child.CorrelationId = Guid.NewGuid();
        if (RejectAt == phase + ":initiator") child.InitiatingUserId = Guid.NewGuid();
        if (RejectAt == phase + ":missing-image") child.PreEntityImages.Clear();
        if (RejectAt == phase + ":caller") api.UserId = Writer;
        if (RejectAt == phase + ":transaction") child.IsInTransaction = false;
        if (RejectAt == phase + ":line") api.InputParameters["LineId"] = Guid.NewGuid();
        if (RejectAt == phase + ":snapshot") actual["vn_snapshotsku"] = "WRONG";
        if (RejectAt == phase + ":total") actual["vn_total"] = new Money(999);
        if (RejectAt == phase + ":result") actual["vn_result"] = new OptionSetValue(100000001);
        if (RejectAt == phase + ":approval-owner") actual["vn_dealowner"] = new EntityReference("systemuser", Guid.NewGuid());
        if (RejectAt == phase + ":approval-manager") actual["vn_approver"] = new EntityReference("systemuser", Guid.NewGuid());
        if (RejectAt == phase + ":approval-pointer") actual["vn_currentapproval"] = new EntityReference("vn_approvalrequest", Guid.NewGuid());
        if (RejectAt == phase + ":parent-image") child.PreEntityImages["PreImage"]["vn_opportunity"] =
            new EntityReference("vn_opportunity", Guid.NewGuid());

        if (api.SharedVariables.Count != 0 || wrapper.SharedVariables.Count != 0 || child.SharedVariables.Count != 0)
            throw new InvalidOperationException("The hosted projection must omit all issuer markers.");
        context = child;
        try { Guard.Execute(this); }
        finally { context = Root; }

        if (conditional != null && (ConcurrencyRace || conditional.Target.RowVersion != saved.RowVersion))
            throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147088254 });

        Writes.Add(phase);
        if (message == "Delete")
        {
            if (!Rows.Remove(target.Id)) throw new InvalidOperationException("Line is already absent.");
            return;
        }
        if (message == "Create")
        {
            Rows.Add(target.Id, actual);
            if (RejectAt == phase + ":saved-snapshot") Rows[target.Id]["vn_total"] = new Money(1);
            return;
        }

        var updated = Copy(saved);
        foreach (var field in actual.Attributes)
            if (!(DropProgress && phase == "Aggregate" && field.Key == "vn_lastprogresson") &&
                !(RejectAt == phase + ":saved-pointer" && field.Key == "vn_currentapproval"))
                updated[field.Key] = field.Value;
        if (target.LogicalName == "vn_opportunity")
            updated.RowVersion = (long.Parse(saved.RowVersion, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        Rows[target.Id] = updated;
    }

    private RemoteExecutionContext Frame(string message, EntityReference target, Guid user, Guid initiator, int stage)
    {
        return new RemoteExecutionContext
        {
            MessageName = message, PrimaryEntityName = target.LogicalName, PrimaryEntityId = target.Id,
            Stage = stage, Mode = 0, Depth = stage == 20 ? 2 : 1, IsInTransaction = true,
            OrganizationId = Root.OrganizationId, CorrelationId = Root.CorrelationId, UserId = user, InitiatingUserId = initiator
        };
    }

    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var field in source.Attributes) copy[field.Key] = field.Value;
        return copy;
    }

    private static Guid PrivilegeId(PrivilegeType kind)
    {
        return new Guid((int)kind + 1, 0, 0, new byte[8]);
    }

    private static SecurityPrivilegeMetadata Privilege(PrivilegeType kind)
    {
        var type = typeof(SecurityPrivilegeMetadata);
        var row = (SecurityPrivilegeMetadata)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        type.GetProperty("PrivilegeId").SetValue(row, PrivilegeId(kind), null);
        type.GetProperty("PrivilegeType").SetValue(row, kind, null);
        return row;
    }

    private sealed class Service : IOrganizationService
    {
        private readonly NativeLineProbe owner;
        private readonly Guid actor;

        public Service(NativeLineProbe owner, Guid actor) { this.owner = owner; this.actor = actor; }

        public Entity Retrieve(string table, Guid id, ColumnSet columns)
        {
            if (actor == owner.DeleteSystemUser && (table != "sdkmessageprocessingstep" && table != "plugintype" &&
                table != "pluginassembly" && table != "sdkmessage" && table != "sdkmessagefilter" &&
                !(table == "systemuser" && id == actor)))
                throw new InvalidOperationException("Projected SYSTEM can only supply native metadata evidence.");
            if (table == "vn_product" && (actor != owner.Caller || !owner.ProductRead))
                throw new InvalidOperationException("Product retrieval requires the authorized business caller.");
            Entity row;
            if (!owner.Rows.TryGetValue(id, out row) || row.LogicalName != table)
                throw new InvalidOperationException("Fixture row missing for " + table);
            return Copy(row);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (actor == owner.DeleteSystemUser)
                throw new InvalidOperationException("Business queries must run as the caller.");
            var expression = (QueryExpression)query;
            var result = new EntityCollection();
            if (expression.EntityName == "role")
            {
                Guid role = (Guid)expression.Criteria.Conditions[0].Values[0];
                if (actor != owner.Caller) throw new InvalidOperationException("Roles require the business caller.");
                Guid user = (Guid)expression.LinkEntities[0].LinkCriteria.Conditions[0].Values[0];
                if ((user == owner.Caller && owner.HasRole &&
                        role == owner.Configuration[owner.SalesAdmin ? "vn_SalesAdministratorRoleId" : "vn_SalesRepRoleId"]) ||
                    (user == owner.ApprovalManager && owner.ManagerRole && role == owner.Configuration["vn_SalesManagerRoleId"]))
                    result.Entities.Add(new Entity("role", role));
            }
            else if (expression.EntityName == "sdkmessageprocessingstep")
            {
                if (owner.CompetingStep) result.Entities.Add(new Entity("sdkmessageprocessingstep", Guid.NewGuid()));
            }
            else if (expression.EntityName == "vn_opportunityline")
            {
                ConditionExpression id = expression.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "vn_opportunitylineid");
                Guid parent = (Guid)expression.Criteria.Conditions.Single(c => c.AttributeName == "vn_opportunity").Values[0];
                if (actor != (id == null ? owner.Reader : owner.Caller))
                    throw new InvalidOperationException("Line totals and exact ID queries require distinct services.");
                foreach (Entity row in owner.Rows.Values.Where(e => e.LogicalName == "vn_opportunityline" &&
                    e.GetAttributeValue<EntityReference>("vn_opportunity").Id == parent &&
                    (id == null || e.Id == (Guid)id.Values[0])))
                    result.Entities.Add(Copy(row));
            }
            else throw new NotSupportedException(expression.EntityName);
            return result;
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            var lineMetadata = request as RetrieveEntityRequest;
            if (actor == owner.DeleteSystemUser && lineMetadata != null && lineMetadata.LogicalName == "vn_opportunityline" &&
                lineMetadata.EntityFilters == EntityFilters.Entity)
            {
                var row = new EntityMetadata();
                row.GetType().GetProperty("ObjectTypeCode").SetValue(row, LineObjectTypeCode, null);
                var response = new RetrieveEntityResponse();
                response.Results["EntityMetadata"] = row;
                return response;
            }
            if (actor == owner.DeleteSystemUser)
                throw new InvalidOperationException("Business requests must run as the caller.");
            if (request.RequestName == "RetrieveEnvironmentVariableValue")
            {
                var result = new OrganizationResponse();
                string name = (string)request["DefinitionSchemaName"];
                result.Results["Value"] = name == "vn_MaxDiscount" ? "30" :
                    name == "vn_ApprovalAmount" ? "50000" : name == "vn_ApprovalDiscount" ? "10" : owner.Configuration[name].ToString("D");
                return result;
            }
            var access = request as RetrievePrincipalAccessRequest;
            if (access != null && actor == owner.Caller && access.Principal.Id == owner.ApprovalManager)
            {
                var result = new RetrievePrincipalAccessResponse();
                result.Results["AccessRights"] = owner.ManagerRead ? AccessRights.ReadAccess : (AccessRights)0;
                return result;
            }
            if (access != null && actor == owner.Caller && access.Principal.Id == actor)
            {
                if (access.Target.LogicalName == "vn_product")
                {
                    owner.UnsupportedProductAccess++;
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147219456 });
                }
                var result = new RetrievePrincipalAccessResponse();
                result.Results["AccessRights"] = AccessRights.ReadAccess |
                    (owner.ParentWrite || access.Target.LogicalName != "vn_opportunity" ? AccessRights.WriteAccess : 0) |
                    (owner.ParentAppendTo || access.Target.LogicalName != "vn_opportunity" ? AccessRights.AppendToAccess : 0) |
                    (owner.DeleteAccessDenied && access.Target.LogicalName == "vn_opportunityline" && owner.Writes.Contains("Latch")
                    ? 0 : AccessRights.DeleteAccess);
                return result;
            }
            var metadata = request as RetrieveEntityRequest;
            if (metadata != null && actor == owner.Caller)
            {
                bool product = metadata.LogicalName == "vn_product";
                var row = new EntityMetadata { OwnershipType = product ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned };
                row.GetType().GetProperty("Privileges").SetValue(row,
                    (product ? new[] { PrivilegeType.Read, PrivilegeType.AppendTo } : LinePrivileges).Select(Privilege).ToArray(), null);
                var result = new RetrieveEntityResponse();
                result.Results["EntityMetadata"] = row;
                return result;
            }
            var tablePrivileges = request as RetrieveUserPrivilegesRequest;
            if (tablePrivileges != null && actor == owner.Caller && tablePrivileges.UserId == actor)
            {
                var result = new RetrieveUserPrivilegesResponse();
                result.Results["RolePrivileges"] = LinePrivileges.Select(kind => new RolePrivilege { PrivilegeId = PrivilegeId(kind) }).ToArray();
                return result;
            }
            var privilege = request as RetrieveUserPrivilegeByPrivilegeIdRequest;
            if (privilege != null && actor == owner.Caller && privilege.UserId == actor)
            {
                owner.ProductPrivilegeChecks++;
                bool allowed = privilege.PrivilegeId == PrivilegeId(PrivilegeType.Read) ? owner.ProductRead : owner.ProductAppendTo;
                var result = new RetrieveUserPrivilegeByPrivilegeIdResponse();
                result.Results["RolePrivileges"] = allowed
                    ? new[] { new RolePrivilege { PrivilegeId = privilege.PrivilegeId, Depth = owner.ProductDepth } }
                    : new RolePrivilege[0];
                return result;
            }
            var update = request as UpdateRequest;
            if (update != null && update.Target.LogicalName == "vn_opportunity" &&
                update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches)
            {
                owner.Dispatch("Update", update.Target, actor, update);
                return new UpdateResponse();
            }
            throw new InvalidOperationException("Unexpected " + request.RequestName);
        }

        public Guid Create(Entity row) { owner.Dispatch("Create", row, actor, null); return row.Id; }
        public void Update(Entity row) { owner.Dispatch("Update", row, actor, null); }
        public void Delete(string table, Guid id) { owner.Dispatch("Delete", new Entity(table, id), actor, null); }
        public void Associate(string table, Guid id, Relationship relation, EntityReferenceCollection children) { throw new NotSupportedException(); }
        public void Disassociate(string table, Guid id, Relationship relation, EntityReferenceCollection children) { throw new NotSupportedException(); }
    }
}

