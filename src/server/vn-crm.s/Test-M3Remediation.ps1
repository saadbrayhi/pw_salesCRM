# Run with Windows PowerShell after building Release.
param([switch]$DevEmptyGuidCompatibility)

$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot 'vn-crm.s/bin/Release'
if ($DevEmptyGuidCompatibility) {
    $release = Join-Path $release 'DevQualificationCompatibility'
}
Add-Type -Path (Join-Path $release 'Microsoft.Xrm.Sdk.dll')
Add-Type -AssemblyName System.ServiceModel
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $release 'vn-crm.s.dll'))
$flags = [Reflection.BindingFlags]'Static, Public, NonPublic'
$correlation = [Guid]::NewGuid()
$results = [System.Collections.Generic.List[bool]]::new()

function Get-Method($type, $name) {
    $assembly.GetType('vn_crm.s.' + $type, $true).GetMethod($name, $flags)
}

function Assert-True($value) {
    if (-not $value) { throw 'Expected the condition to be true.' }
}

function Assert-CrmError($expectedMessage, [scriptblock]$action) {
    try {
        & $action | Out-Null
    } catch {
        $observed = $_.Exception.InnerException.Message
        if ($observed -match $expectedMessage) { return }
        throw "Expected $expectedMessage. Received $observed."
    }

    throw "Expected $expectedMessage, but the call succeeded."
}

function Test-Case($name, [scriptblock]$action) {
    try {
        & $action | Out-Null
        $results.Add($true)
        Write-Output "PASS $name"
    } catch {
        $results.Add($false)
        Write-Output "FAIL $name - $($_.Exception.Message)"
    }
}

$leadProbeReferences = @(
    (Join-Path $release 'Microsoft.Xrm.Sdk.dll'),
    (Join-Path $release 'Microsoft.Crm.Sdk.Proxy.dll'),
    [Runtime.Serialization.DataContractSerializer].Assembly.Location
)
Add-Type -ReferencedAssemblies $leadProbeReferences -TypeDefinition @'
using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

public sealed class LegacyLeadUpdateProbe : IServiceProvider, IOrganizationServiceFactory, IOrganizationService, ITracingService
{
    private Guid? serviceUser;

    public LegacyLeadUpdateProbe(RemoteExecutionContext context, Guid currencyId)
    {
        Context = context;
        CurrencyId = currencyId;
        CallerCanWrite = true;
        HasSalesRole = true;
    }

    public RemoteExecutionContext Context { get; private set; }
    public Entity SavedLead { get; set; }
    public bool TechnicalCaller { get; set; }
    public bool HasSalesRole { get; set; }
    private readonly Guid callerUnit = Guid.NewGuid();
    private readonly Guid salesAdminRole = Guid.NewGuid();

    public Guid CurrencyId { get; private set; }
    public bool CallerCanWrite { get; set; }
    public int WriteChecks { get; private set; }

    public object GetService(Type type)
    {
        if (type == typeof(IPluginExecutionContext))
            return Context;
        if (type == typeof(IOrganizationServiceFactory) || type == typeof(ITracingService))
            return this;
        return null;
    }

    public IOrganizationService CreateOrganizationService(Guid? userId)
    {
        serviceUser = userId;
        return this;
    }

    public Entity Retrieve(string name, Guid id, ColumnSet columns)
    {
        if (SavedLead != null && serviceUser == Context.InitiatingUserId)
        {
            if (name == "vn_lead" && id == SavedLead.Id)
                return SavedLead;
            if (name == "systemuser" && id == Context.InitiatingUserId)
            {
                var caller = new Entity(name, id);
                caller["isdisabled"] = false;
                caller["businessunitid"] = new EntityReference("businessunit", callerUnit);
                return caller;
            }
        }
        if (name != "organization" || id != Context.OrganizationId)
            throw new NotSupportedException();

        var organization = new Entity(name, id);
        organization["basecurrencyid"] = new EntityReference("transactioncurrency", CurrencyId);
        return organization;
    }

    public OrganizationResponse Execute(OrganizationRequest request)
    {
        if (request.RequestName == "RetrieveEnvironmentVariableValue" && SavedLead != null)
        {
            string name = (string)request["DefinitionSchemaName"];
            Guid id;
            switch (name)
            {
                case "vn_SalesAdministratorRoleId": id = salesAdminRole; break;
                case "vn_InternalWriterId": id = TechnicalCaller ? Context.InitiatingUserId : Guid.NewGuid(); break;
                default: id = Guid.NewGuid(); break;
            }
            var configuration = new OrganizationResponse();
            configuration.Results["Value"] = id.ToString("D");
            return configuration;
        }
        var access = request as RetrievePrincipalAccessRequest;
        if (access == null || serviceUser != Context.InitiatingUserId ||
            access.Principal.LogicalName != "systemuser" || access.Principal.Id != Context.InitiatingUserId ||
            access.Target.LogicalName != "vn_lead" || access.Target.Id != Context.PrimaryEntityId)
            throw new InvalidOperationException("Expected a Write access check for the initiating caller and this Lead.");

        WriteChecks++;
        var response = new RetrievePrincipalAccessResponse();
        response.Results["AccessRights"] = CallerCanWrite ? AccessRights.WriteAccess : (AccessRights)0;
        return response;
    }

    public readonly System.Collections.Generic.List<string> TraceLines = new System.Collections.Generic.List<string>();
    public void Trace(string format, params object[] args)
    {
        TraceLines.Add(string.Format(format, args));
    }
    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        var roles = query as QueryExpression;
        if (SavedLead == null || serviceUser != Context.InitiatingUserId ||
            roles == null || roles.EntityName != "role")
            throw new NotSupportedException();

        var result = new EntityCollection();
        if (HasSalesRole && (Guid)roles.Criteria.Conditions[0].Values[0] == salesAdminRole)
            result.Entities.Add(new Entity("role", salesAdminRole));
        return result;
    }
    public Guid Create(Entity entity) { throw new NotSupportedException(); }
    public void Update(Entity entity) { throw new NotSupportedException(); }
    public void Delete(string name, Guid id) { throw new NotSupportedException(); }
    public void Associate(string name, Guid id, Relationship relation, EntityReferenceCollection targets) { throw new NotSupportedException(); }
    public void Disassociate(string name, Guid id, Relationship relation, EntityReferenceCollection targets) { throw new NotSupportedException(); }
}
'@

$leadGuard = $assembly.CreateInstance('vn_crm.s.Plugins.SalesGuard')
$executeLeadGuard = $leadGuard.GetType().GetMethod('Execute')
$newLeadStatus = 100000000
$contactedLeadStatus = 100000001
$qualifiedLeadStatus = 100000002

function New-LegacyLeadUpdateProbe([int]$PreviousState = 0, [int]$PreviousStatus = 1) {
    $leadId = [Guid]::NewGuid()
    $currencyId = [Guid]::NewGuid()
    $previous = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $leadId)
    $previous.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($PreviousState)
    $previous.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($PreviousStatus)
    $previous.Attributes['vn_name'] = 'Lead topic'
    $previous.Attributes['vn_lastname'] = 'Prospect'
    $previous.Attributes['vn_source'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000000)
    $previous.Attributes['vn_rating'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    $previous.Attributes['vn_email'] = 'prospect@example.com'
    $previous.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date.AddDays(1)
    $previous.Attributes['transactioncurrencyid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('transactioncurrency', $currencyId)

    $context = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
    $context.Stage = 20
    $context.IsInTransaction = $true
    $context.OrganizationId = [Guid]::NewGuid()
    $context.InitiatingUserId = [Guid]::NewGuid()
    $context.UserId = [Guid]::NewGuid()
    $context.CorrelationId = $correlation
    $context.PrimaryEntityName = 'vn_lead'
    $context.PrimaryEntityId = $leadId
    $context.MessageName = 'Update'
    $context.PreEntityImages['PreImage'] = $previous
    $context.InputParameters['Target'] = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $leadId)

    return [LegacyLeadUpdateProbe]::new($context, $currencyId)
}

function Invoke-LeadGuard($probe) {
    $executeLeadGuard.Invoke($leadGuard, @($probe.PSObject.BaseObject))
}

function New-DisqualificationCallbackProbe {
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $child = $probe.Context
    $child.UserId = $child.InitiatingUserId
    $child.Depth = 2
    $child.MessageName = 'SetStateDynamicEntity'
    $child.InputParameters.Clear()
    $child.InputParameters['EntityMoniker'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', $child.PrimaryEntityId)
    $child.InputParameters['State'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $child.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
    $probe.SavedLead = $child.PreEntityImages['PreImage']
    $probe.SavedLead.Attributes['vn_disqualificationreason'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000000)
    $probe.SavedLead.Attributes['vn_disqualificationcomments'] = '  Disqualification evidence  '
    $probe.SavedLead.Attributes['ownerid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
    $probe.SavedLead.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', [Guid]::NewGuid())
    $child.PreEntityImages.Clear()

    $context = $child
    foreach ($i in 1..2) {
        $parent = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
        $parent.Stage = 30
        $parent.MessageName = 'Update'
        $parent.PrimaryEntityName = 'vn_lead'
        $parent.PrimaryEntityId = $child.PrimaryEntityId
        $parent.IsInTransaction = $true
        $parent.OrganizationId = $child.OrganizationId
        $parent.CorrelationId = $child.CorrelationId
        $parent.UserId = $child.UserId
        $parent.InitiatingUserId = $child.InitiatingUserId
        $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $child.PrimaryEntityId)
        $target.Attributes['statecode'] = $child.InputParameters['State']
        $target.Attributes['statuscode'] = $child.InputParameters['Status']
        $parent.InputParameters['Target'] = $target
        $context.ParentContext = $parent
        $context = $parent
    }
    return $probe
}

Test-Case 'PL02 revalidates disqualification in the observed two-Update lifecycle callback' {
    $probe = New-DisqualificationCallbackProbe
    Invoke-LeadGuard $probe
    Assert-True ($probe.WriteChecks -eq 1)
}

function New-LiveDisqualificationCallbackProbe {
    $probe = New-DisqualificationCallbackProbe
    $child = $probe.Context
    $inner = $child.ParentContext.InputParameters['Target']
    $outer = $child.ParentContext.ParentContext.InputParameters['Target']
    $saved = $probe.SavedLead
    $saved.Attributes['exchangerate'] = [decimal]1
    $inner.Attributes['exchangerate'] = [decimal]1
    $inner.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $child.UserId)
    $inner.Attributes['modifiedon'] = [DateTime]::UtcNow
    $inner.Attributes['modifiedonbehalfby'] = $null
    $inner.Attributes['transactioncurrencyid'] = $saved.Attributes['transactioncurrencyid']
    $inner.Attributes['vn_budget'] = $null
    $inner.Attributes['vn_budget_base'] = $null
    $inner.Attributes['vn_disqualificationcomments'] = $saved.Attributes['vn_disqualificationcomments'].Trim()
    $inner.Attributes['vn_disqualifiedon'] = [DateTime]::SpecifyKind([DateTime]::UtcNow, [DateTimeKind]::Unspecified)
    $inner.Attributes['vn_leadid'] = $child.PrimaryEntityId
    $outer.Attributes['vn_leadid'] = $child.PrimaryEntityId
    return $probe
}

Test-Case 'PL02 BR07 accepts the complete live inner Update payload with nullable Budget echoes' {
    $probe = New-LiveDisqualificationCallbackProbe
    Invoke-LeadGuard $probe
    Assert-True ($probe.WriteChecks -eq 1)
    Assert-True (($probe.TraceLines -join "`n") -match 'accepted verified BR07')
}

Test-Case 'PL02 BR07 accepts only unchanged typed Budget and Budget Base echoes' {
    $probe = New-LiveDisqualificationCallbackProbe
    $inner = $probe.Context.ParentContext.InputParameters['Target']
    foreach ($name in 'vn_budget', 'vn_budget_base') {
        $probe.SavedLead.Attributes[$name] = [Microsoft.Xrm.Sdk.Money]::new([decimal]120.25)
        $inner.Attributes[$name] = [Microsoft.Xrm.Sdk.Money]::new([decimal]120.25)
    }
    Invoke-LeadGuard $probe
    $inner.Attributes['vn_budget_base'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]120.26)
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
}

Test-Case 'PL02 BR07 rejects injected, stale, future and malformed disqualification stamps' {
    foreach ($stamp in @([DateTime]::UtcNow.AddHours(-1), [DateTime]::UtcNow.AddMinutes(1), '2026-12-29T00:00:00Z', $null)) {
        $probe = New-LiveDisqualificationCallbackProbe
        $inner = $probe.Context.ParentContext.InputParameters['Target']
        $inner.Attributes['vn_disqualifiedon'] = $stamp
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }

    $probe = New-LiveDisqualificationCallbackProbe
    $wrapper = $probe.Context.ParentContext
    $wrapper.ParentContext.InputParameters['Target'].Attributes['vn_disqualifiedon'] = [DateTime]::UtcNow
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }

    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $probe.Context.InputParameters['Target'].Attributes['vn_disqualifiedon'] = [DateTime]::UtcNow
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
}

Test-Case 'PL02 BR07 rejects altered inner fields and denies the same payload outside its native ancestry' {
    foreach ($mutation in @(
        { $inner.Attributes['vn_disqualificationcomments'] = 'Different saved evidence' }
        { $inner.Attributes.Remove('vn_disqualifiedon') | Out-Null }
        { $inner.Attributes['vn_budget'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]1) }
        { $inner.Attributes['vn_budget_base'] = [decimal]0 }
        { $inner.Attributes['exchangerate'] = [decimal]2 }
        { $inner.Attributes['transactioncurrencyid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('transactioncurrency', [Guid]::NewGuid()) }
        { $inner.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid()) }
        { $inner.Attributes['modifiedonbehalfby'] = $inner.Attributes['modifiedby'] }
        { $inner.Attributes['modifiedon'] = 'wrong type' }
        { $inner.Attributes['ownerid'] = $probe.SavedLead.Attributes['ownerid'] }
        { $inner.Attributes['vn_qualifiedon'] = [DateTime]::UtcNow }
        { $outer.Attributes['vn_disqualificationcomments'] = $inner.Attributes['vn_disqualificationcomments'] }
        { $wrapper.InitiatingUserId = [Guid]::NewGuid() }
        { $wrapper.ParentContext = $null }
    )) {
        $probe = New-LiveDisqualificationCallbackProbe
        $wrapper = $probe.Context.ParentContext
        $inner = $wrapper.InputParameters['Target']
        $outer = $wrapper.ParentContext.InputParameters['Target']
        & $mutation
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }
}

Test-Case 'PL02 BR07 diagnostics distinguish missing and invalid ancestor Targets without logging values' {
    $probe = New-DisqualificationCallbackProbe
    $wrapper = $probe.Context.ParentContext
    $root = $wrapper.ParentContext
    $wrapper.InputParameters.Remove('Target') | Out-Null
    $root.InputParameters['Target'].Attributes['statuscode'] = 'private-payload-value'

    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    $trace = $probe.TraceLines -join "`n"
    Assert-True ($trace -match 'inner Update check.*TargetPresent=False')
    Assert-True ($trace -match 'outer Update check.*TargetMatches=True.*StatusPresent=True; Status=String; DestinationMatches=False')
    Assert-True ($trace -notmatch 'private-payload-value' -and $trace -notmatch $probe.Context.PrimaryEntityId.ToString())
    Assert-True ($trace -notmatch 'reading saved Lead')
}

Test-Case 'PL02 BR07 diagnostics identify the saved-record validation boundary without logging comments' {
    $probe = New-DisqualificationCallbackProbe
    $probe.SavedLead.Attributes['vn_disqualificationreason'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(42)
    Assert-CrmError 'CRM001' { Invoke-LeadGuard $probe }
    $trace = $probe.TraceLines -join "`n"
    Assert-True ($trace -match 'InnerMatches=True; OuterMatches=True; ExtraAncestor=False')
    Assert-True ($trace -match 'saved Lead check.*LeadMatches=True' -and $trace -match 'CommentsNonblank=True')
    Assert-True ($trace -match 'validating saved Open state' -and $trace -notmatch 'Disqualification evidence')
    Assert-True ($trace -notmatch 'accepted verified BR07')
}

Test-Case 'PL02 disqualification Update stamps UTC and trims comments for supported reasons' {
    foreach ($reason in 100000000, 100000001, 100000002) {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
        $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
        $target.Attributes['vn_disqualificationreason'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($reason)
        $target.Attributes['vn_disqualificationcomments'] = '  Disqualification evidence  '
        $before = [DateTime]::UtcNow
        Invoke-LeadGuard $probe
        $stamp = $target.Attributes['vn_disqualifiedon']
        Assert-True ($stamp.Kind -eq [DateTimeKind]::Utc -and $stamp -ge $before -and $stamp -le [DateTime]::UtcNow)
        Assert-True ($target.Attributes['vn_disqualificationcomments'] -ceq 'Disqualification evidence')
    }
}

Test-Case 'PL02 denies direct Lead legacy state requests even with valid saved disqualification evidence' {
    foreach ($message in 'SetState', 'SetStateDynamicEntity') {
        $probe = New-DisqualificationCallbackProbe
        $probe.Context.MessageName = $message
        $probe.Context.ParentContext = $null
        $probe.Context.SharedVariables['tag'] = 'BR07'
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
        Assert-True ($probe.WriteChecks -eq 0)
    }
}

Test-Case 'PL02 rejects mismatched disqualification records, parent contexts and payloads' {
    foreach ($mutation in @(
        { $child.PrimaryEntityId = [Guid]::NewGuid() }
        { $wrapper.InputParameters['Target'].Id = [Guid]::NewGuid() }
        { $root.InputParameters['Target'].Id = [Guid]::NewGuid() }
        { $wrapper.UserId = [Guid]::NewGuid() }
        { $root.InitiatingUserId = [Guid]::NewGuid() }
        { $root.OrganizationId = [Guid]::NewGuid() }
        { $root.CorrelationId = [Guid]::NewGuid() }
        { $root.IsInTransaction = $false }
        { $child.IsInTransaction = $false }
        { $root.MessageName = 'SetState' }
        { $root.InputParameters['Target'].Attributes['ownerid'] = $probe.SavedLead.Attributes['ownerid'] }
        { $wrapper.InputParameters['Target'].Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000002) }
        { $child.InputParameters['State'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0) }
    )) {
        $probe = New-DisqualificationCallbackProbe
        $child = $probe.Context
        $wrapper = $child.ParentContext
        $root = $wrapper.ParentContext
        & $mutation
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
        Assert-True ($probe.WriteChecks -eq 0)
    }
}

Test-Case 'PL02 disqualification callback requires sales scope and effective caller Write rights' {
    foreach ($condition in 'CallerCanWrite', 'HasSalesRole', 'TechnicalCaller') {
        $probe = New-DisqualificationCallbackProbe
        $probe.$condition = $condition -eq 'TechnicalCaller'
        Assert-CrmError 'CRM006' { Invoke-LeadGuard $probe }
    }
}

Test-Case 'PL02 disqualification callback rejects invalid reasons, missing comments and missing Duplicate evidence' {
    foreach ($mutation in @(
        { $saved.Attributes['vn_disqualificationreason'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(42) }
        { $saved.Attributes['vn_disqualificationreason'] = $null }
        { $saved.Attributes['vn_disqualificationcomments'] = '    ' }
        { $saved.Attributes['vn_disqualificationreason'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003) }
    )) {
        $probe = New-DisqualificationCallbackProbe
        $saved = $probe.SavedLead
        & $mutation
        Assert-CrmError 'CRM001' { Invoke-LeadGuard $probe }
    }
}

Test-Case 'PL02 rejects replayed disqualification callbacks and changes to closed Leads' {
    $probe = New-DisqualificationCallbackProbe
    $probe.SavedLead.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $probe.SavedLead.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }

    foreach ($field in 'statecode', 'vn_disqualificationcomments') {
        $probe = New-LegacyLeadUpdateProbe -PreviousState 1 -PreviousStatus 100000003
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes[$field] = if ($field -eq 'statecode') { [Microsoft.Xrm.Sdk.OptionSetValue]::new(0) } else { 'Edited' }
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }
}

Test-Case 'CA01 saves Next Step and Next Follow-up on New and Contacted Leads without persisting timezone metadata' {
    foreach ($status in $newLeadStatus, $contactedLeadStatus) {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $status
        $target = $probe.Context.InputParameters['Target']
        $date = [DateTime]::UtcNow.Date.AddDays(-1)
        $target.Attributes['vn_nextstep'] = 'Call the prospect'
        $target.Attributes['vn_nextfollowupdate'] = $date
        $target.Attributes['timezoneruleversionnumber'] = [int]0
        Invoke-LeadGuard $probe
        Assert-True ($target.Attributes.Count -eq 2 -and !$target.Contains('timezoneruleversionnumber'))
        Assert-True ($target.Attributes['vn_nextfollowupdate'] -eq $date -and $target.Attributes['vn_nextstep'] -eq 'Call the prospect')
    }
}
Test-Case 'Ordinary Lead saves can set and clear the optional Buying Target Date' {
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $target = $probe.Context.InputParameters['Target']
    $date = [DateTime]::UtcNow.Date.AddDays(3)
    $target.Attributes['vn_buyingtargetdate'] = $date
    $target.Attributes['timezoneruleversionnumber'] = [int]::MaxValue
    Invoke-LeadGuard $probe
    Assert-True (!$target.Contains('timezoneruleversionnumber') -and $target.Attributes['vn_buyingtargetdate'] -eq $date)

    # The exported Lead Update pre-image omits Buying Target Date.
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['vn_buyingtargetdate'] = $null
    $target.Attributes['timezoneruleversionnumber'] = [int]-1
    Invoke-LeadGuard $probe
    Assert-True (!$target.Contains('timezoneruleversionnumber') -and $target.Contains('vn_buyingtargetdate'))
    Assert-True ($null -eq $target.Attributes['vn_buyingtargetdate'])
}
Test-Case 'Open Lead follow-up remains required with and without a timezone echo' {
    foreach ($echo in $false, $true) {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['vn_nextfollowupdate'] = $null
        if ($echo) { $target.Attributes['timezoneruleversionnumber'] = 0 }
        Assert-CrmError 'CRM001.*follow-up' { Invoke-LeadGuard $probe }
    }
}
Test-Case 'Lead date changes reject malformed timezone echoes' {
    foreach ($echo in $null, '0', [long]0, $false, [decimal]0, -2, [int]::MinValue) {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date
        $target.Attributes['timezoneruleversionnumber'] = $echo
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }
}
Test-Case 'Ordinary Lead metadata requires a supported date save' {
    foreach ($field in '', 'vn_nextstep', 'vn_nextfollowupdate', 'vn_buyingtargetdate', 'vn_qualifiedon') {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['timezoneruleversionnumber'] = 0
        if ($field -eq 'vn_qualifiedon') { $target.Attributes[$field] = [DateTime]::UtcNow }
        elseif ($field) {
            $target.Attributes[$field] = 'text'
            if ($field -eq 'vn_buyingtargetdate') { $target.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date }
        }
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }
}
Test-Case 'Lead date echoes cannot authorize ownership changes, protected links or qualification' {
    foreach ($field in 'ownerid', 'owningbusinessunit', 'vn_opportunity', 'vn_qualifiedon', 'statuscode') {
        $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date
        $target.Attributes['timezoneruleversionnumber'] = 0
        $target.Attributes[$field] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
        if ($field -eq 'vn_qualifiedon') { $target.Attributes[$field] = [DateTime]::UtcNow }
        if ($field -eq 'statuscode') { $target.Attributes[$field] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($qualifiedLeadStatus) }
        $code = if ($field -in 'ownerid', 'owningbusinessunit') { 'CRM018' } else { 'CRM005' }
        Assert-CrmError $code { Invoke-LeadGuard $probe }
    }
}
Test-Case 'Closed and uncorrected legacy Leads reject ordinary date saves with timezone echoes' {
    foreach ($status in 1, $qualifiedLeadStatus, 100000003) {
        $state = if ($status -eq 1) { 0 } else { 1 }
        $probe = New-LegacyLeadUpdateProbe -PreviousState $state -PreviousStatus $status
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date
        $target.Attributes['timezoneruleversionnumber'] = 0
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    }
}
Test-Case 'A date echo does not waive Contacted Next Step validation' {
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
    $target.Attributes['vn_nextfollowupdate'] = [DateTime]::UtcNow.Date
    $target.Attributes['timezoneruleversionnumber'] = 0
    Assert-CrmError 'CRM001.*Next Step' { Invoke-LeadGuard $probe }
}
Test-Case 'A legacy Lead accepts a status-only correction using the actual caller' {
    $probe = New-LegacyLeadUpdateProbe
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    Invoke-LeadGuard $probe
    Assert-True ($target.Attributes['statuscode'].Value -eq $newLeadStatus -and $probe.WriteChecks -eq 1)
    Assert-True ($target.Attributes.Count -eq 1)
    Assert-True ($probe.Context.PreEntityImages['PreImage'].Attributes['statuscode'].Value -eq 1)
}
Test-Case 'An ordinary save cannot silently normalize a legacy Lead' {
    $probe = New-LegacyLeadUpdateProbe
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['vn_name'] = 'Updated topic'
    Assert-CrmError 'CRM005.*Active/New' { Invoke-LeadGuard $probe }
    Assert-True (-not $target.Contains('statuscode'))
}
Test-Case 'Ordinary Lead saves strip only a verified primary ID echo' {
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $context = $probe.Context
    $target = $context.InputParameters['Target']
    $target.Attributes['vn_name'] = 'Updated topic'
    $target.Attributes['vn_leadid'] = $target.Id
    Invoke-LeadGuard $probe
    Assert-True (-not $target.Contains('vn_leadid'))
    $target.Attributes['vn_leadid'] = $target.Id.ToString('D')
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    $target.Attributes['vn_leadid'] = $target.Id
    $context.PrimaryEntityId = [Guid]::NewGuid()
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
}

Test-Case 'A legacy Lead accepts an explicit Active/New correction' {
    $probe = New-LegacyLeadUpdateProbe
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    Invoke-LeadGuard $probe
    Assert-True ($target.Attributes['statuscode'].Value -eq $newLeadStatus -and $probe.WriteChecks -eq 1)
}
Test-Case 'A legacy Lead correction rejects explicit legacy, Contacted, Qualified and inactive destinations' {
    foreach ($choice in @(@{State=0;Status=1}, @{State=0;Status=$contactedLeadStatus},
                         @{State=1;Status=$qualifiedLeadStatus}, @{State=1;Status=$newLeadStatus})) {
        $probe = New-LegacyLeadUpdateProbe
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($choice.State)
        $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($choice.Status)
        Assert-CrmError 'CRM005.*Active/New' { Invoke-LeadGuard $probe }
        Assert-True ($target.Attributes['statuscode'].Value -eq $choice.Status)
    }
}
Test-Case 'A legacy Lead correction requires caller Write access' {
    $probe = New-LegacyLeadUpdateProbe
    $probe.CallerCanWrite = $false
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    Assert-CrmError 'CRM006.*not authorized' { Invoke-LeadGuard $probe }
    Assert-True ($probe.WriteChecks -eq 1)
}
Test-Case 'A legacy Lead correction retains BR01 required-field validation' {
    $probe = New-LegacyLeadUpdateProbe
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    $previous = $probe.Context.PreEntityImages['PreImage']
    $previous.Attributes['vn_lastname'] = ''
    Assert-CrmError 'CRM001.*Last Name' { Invoke-LeadGuard $probe }
    Assert-True ($previous.Attributes['statuscode'].Value -eq 1)
}
Test-Case 'A legacy Lead correction retains the base currency rule' {
    $probe = New-LegacyLeadUpdateProbe
    $probe.Context.PreEntityImages['PreImage'].Attributes['transactioncurrencyid'] =
        [Microsoft.Xrm.Sdk.EntityReference]::new('transactioncurrency', [Guid]::NewGuid())
    $probe.Context.InputParameters['Target'].Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    Assert-CrmError 'CRM008.*base currency' { Invoke-LeadGuard $probe }
}
Test-Case 'A legacy Lead correction rejects owner changes and protected qualification fields' {
    $probe = New-LegacyLeadUpdateProbe
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    $target.Attributes['ownerid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
    Assert-CrmError 'CRM018' { Invoke-LeadGuard $probe }
    $target.Attributes.Remove('ownerid') | Out-Null
    $target.Attributes['vn_opportunity'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    Assert-True ($probe.WriteChecks -eq 0)
}
Test-Case 'A legacy Lead correction requires the pre-image to match the target record' {
    $probe = New-LegacyLeadUpdateProbe
    $probe.Context.PreEntityImages['PreImage'].Id = [Guid]::NewGuid()
    $probe.Context.InputParameters['Target'].Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
    Assert-True ($probe.WriteChecks -eq 0)
}
Test-Case 'Closed or already Contacted Leads cannot use legacy normalization' {
    foreach ($choice in @(@{State=1;Status=1}, @{State=1;Status=$qualifiedLeadStatus},
                         @{State=0;Status=$contactedLeadStatus})) {
        $probe = New-LegacyLeadUpdateProbe -PreviousState $choice.State -PreviousStatus $choice.Status
        $target = $probe.Context.InputParameters['Target']
        $target.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
        $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($newLeadStatus)
        Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
        Assert-True ($probe.WriteChecks -eq 0)
    }
}
Test-Case 'A canonical Lead can still become Contacted and cannot be returned to legacy status' {
    $probe = New-LegacyLeadUpdateProbe -PreviousStatus $newLeadStatus
    $target = $probe.Context.InputParameters['Target']
    $target.Attributes['vn_nextstep'] = 'Schedule a call'
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
    Invoke-LeadGuard $probe
    Assert-True ($target.Attributes['statuscode'].Value -eq $contactedLeadStatus -and $probe.WriteChecks -eq 0)
    $target.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    Assert-CrmError 'CRM005' { Invoke-LeadGuard $probe }
}
Test-Case 'The ordinary Lead open-state rule still rejects legacy status 1' {
    $validate = Get-Method 'Domain.LeadRules' 'ValidateOpenState'
    Assert-CrmError 'CRM005.*Lead must be open' { $validate.Invoke($null, @([int]0, [int]1, $correlation)) }
}

$budget = Get-Method 'Domain.OpportunityRules' 'ValidateBudget'
Test-Case 'Budget accepts null' { $budget.Invoke($null, @($null, $correlation)) }
Test-Case 'Budget accepts zero' { $budget.Invoke($null, @([decimal]0, $correlation)) }
Test-Case 'Budget accepts a positive amount' { $budget.Invoke($null, @([decimal]123.45, $correlation)) }
Test-Case 'Budget rejects a negative amount' {
    Assert-CrmError 'CRM008.*Budget' { $budget.Invoke($null, @([decimal]-1, $correlation)) }
}

$selection = Get-Method 'CustomApi.QualificationData' 'ReadCustomerSelection'
$params = [Microsoft.Xrm.Sdk.ParameterCollection]::new()
$accountId = [Guid]::NewGuid()
$contactId = [Guid]::NewGuid()

Test-Case 'EXT10 omitted Account and Contact select both-new' {
    $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
    $selection.Invoke($null, $arguments)
    Assert-True ($null -eq $arguments[3] -and $null -eq $arguments[4])
}
Test-Case 'EXT10 null SDK slots select both-new' {
    $params['ExistingAccountId'] = $null
    $params['ExistingContactId'] = $null
    $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
    $selection.Invoke($null, $arguments)
    Assert-True ($params.Contains('ExistingAccountId') -and $params.Contains('ExistingContactId'))
    Assert-True ($null -eq $arguments[3] -and $null -eq $arguments[4])
}
Test-Case 'EXT10 accepts Account only for a new Contact' {
    $params['ExistingAccountId'] = $accountId
    $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
    $selection.Invoke($null, $arguments)
    Assert-True ($arguments[3] -eq $accountId -and $null -eq $arguments[4])
}
Test-Case 'EXT10 accepts both selected customer IDs' {
    $params['ExistingAccountId'] = $accountId
    $params['ExistingContactId'] = $contactId
    $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
    $selection.Invoke($null, $arguments)
    Assert-True ($arguments[3] -eq $accountId -and $arguments[4] -eq $contactId)
}
Test-Case 'EXT10 rejects Contact without Account' {
    $params['ExistingAccountId'] = $null
    Assert-CrmError 'CRM003.*Select an Account' {
        $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
    }
}
if ($DevEmptyGuidCompatibility) {
    Test-Case 'EXT10 DEV treats two zero GUIDs as both-new' {
        $params['ExistingAccountId'] = [Guid]::Empty
        $params['ExistingContactId'] = [Guid]::Empty
        $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
        $selection.Invoke($null, $arguments)
        Assert-True ($null -eq $arguments[3] -and $null -eq $arguments[4])
    }
    Test-Case 'EXT10 DEV accepts an existing Account with a zero Contact GUID' {
        $params['ExistingAccountId'] = $accountId
        $params['ExistingContactId'] = [Guid]::Empty
        $arguments = @($params.PSObject.BaseObject, $correlation, $null, $null, $null)
        $selection.Invoke($null, $arguments)
        Assert-True ($arguments[3] -eq $accountId -and $null -eq $arguments[4])
    }
    Test-Case 'EXT10 DEV rejects an existing Contact with a zero Account GUID' {
        $params['ExistingAccountId'] = [Guid]::Empty
        $params['ExistingContactId'] = $contactId
        Assert-CrmError 'CRM003.*Select an Account' {
            $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
        }
    }
} else {
    Test-Case 'EXT10 Release rejects a zero Account GUID' {
        $params['ExistingAccountId'] = [Guid]::Empty
        $params['ExistingContactId'] = $null
        Assert-CrmError 'CRM003.*ExistingAccountId' {
            $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
        }
    }
    Test-Case 'EXT10 Release rejects a zero Contact GUID' {
        $params['ExistingAccountId'] = $accountId
        $params['ExistingContactId'] = [Guid]::Empty
        Assert-CrmError 'CRM003.*ExistingContactId' {
            $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
        }
    }
}
Test-Case 'EXT10 rejects a string in the Account GUID slot' {
    $params['ExistingAccountId'] = $accountId.ToString()
    $params['ExistingContactId'] = $null
    Assert-CrmError 'CRM003.*ExistingAccountId' {
        $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
    }
}

Test-Case 'EXT10 rejects a string in the Contact GUID slot' {
    $params['ExistingAccountId'] = $accountId
    $params['ExistingContactId'] = $contactId.ToString()
    Assert-CrmError 'CRM003.*ExistingContactId' {
        $selection.Invoke($null, @($params.PSObject.BaseObject, $correlation, $null, $null, $null))
    }
}

$fields = Get-Method 'Security.ProtectedOperationScope' 'HasQualificationFields'
$lead = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead')
foreach ($name in 'vn_account','vn_contact','vn_opportunity','vn_qualifiedon','statecode','statuscode') {
    $lead.Attributes[$name] = 'value'
}
Test-Case 'EXT10 Lead guard accepts the full Update field set' {
    Assert-True ($fields.Invoke($null, @($lead.PSObject.BaseObject, 'Update', $false)))
}
$lead.Attributes.Remove('statecode') | Out-Null
Test-Case 'EXT10 Lead guard requires the full initiating field set' {
    Assert-True (-not $fields.Invoke($null, @($lead.PSObject.BaseObject, 'Update', $false)))
}
Test-Case 'EXT10 Lead guard accepts a split Update field set' {
    Assert-True ($fields.Invoke($null, @($lead.PSObject.BaseObject, 'Update', $true)))
}
$lead.Attributes['ownerid'] = 'value'
Test-Case 'EXT10 Lead guard rejects an unexpected owner field' {
    Assert-True (-not $fields.Invoke($null, @($lead.PSObject.BaseObject, 'Update', $true)))
}

$bpf = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunitysalesprocess')
foreach ($name in 'bpf_vn_opportunityid','activestageid','traversedpath') {
    $bpf.Attributes[$name] = 'value'
}
Test-Case 'EXT10 BPF guard accepts the Create field set' {
    Assert-True ($fields.Invoke($null, @($bpf.PSObject.BaseObject, 'Create', $false)))
}
Test-Case 'EXT10 BPF guard rejects Update' {
    Assert-True (-not $fields.Invoke($null, @($bpf.PSObject.BaseObject, 'Update', $false)))
}
$bpf.Attributes['statecode'] = 'value'
Test-Case 'EXT10 BPF guard rejects an unexpected state field' {
    Assert-True (-not $fields.Invoke($null, @($bpf.PSObject.BaseObject, 'Create', $false)))
}

$opportunity = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity')
$opportunity.Attributes['vn_originatinglead'] = 'value'
$opportunity.Attributes['vn_budget'] = 'value'
Test-Case 'EXT10 Opportunity guard permits the optional Budget field' {
    Assert-True ($fields.Invoke($null, @($opportunity.PSObject.BaseObject, 'Create', $false)))
}
$opportunity.Attributes['vn_currentapproval'] = 'value'
Test-Case 'EXT10 Opportunity guard rejects an unexpected approval field' {
    Assert-True (-not $fields.Invoke($null, @($opportunity.PSObject.BaseObject, 'Create', $false)))
}

$normalize = Get-Method 'Security.ProtectedOperationScope' 'CopyProtectedBusinessPayload'
foreach ($schema in @(
    @{ Table = 'vn_lead'; Id = 'vn_leadid' },
    @{ Table = 'vn_opportunity'; Id = 'vn_opportunityid' },
    @{ Table = 'vn_opportunitysalesprocess'; Id = 'businessprocessflowinstanceid' },
    @{ Table = 'vn_opportunityline'; Id = 'vn_opportunitylineid' },
    @{ Table = 'vn_approvalrequest'; Id = 'vn_approvalrequestid' }
)) {
    Test-Case "EXT10 compares $($schema.Table) business values with platform columns present" {
        $target = [Microsoft.Xrm.Sdk.Entity]::new($schema.Table, [Guid]::NewGuid())
        $target.Attributes[$schema.Id] = $target.Id
        $target.Attributes['modifiedon'] = [DateTime]::UtcNow
        $target.Attributes['ownerid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
        $payload = $normalize.Invoke($null, @($target.PSObject.BaseObject))
        Assert-True ($payload.Attributes.Count -eq 1 -and $payload.Contains('ownerid'))
        Assert-True ($target.Attributes.Count -eq 3)
    }
}
Test-Case 'EXT10 retains a mismatched primary ID, writable platform fields and the BU' {
    $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', [Guid]::NewGuid())
    $target.Attributes['vn_leadid'] = [Guid]::NewGuid()
    $target.Attributes['timezoneruleversionnumber'] = 1
    $target.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', [Guid]::NewGuid())
    $payload = $normalize.Invoke($null, @($target.PSObject.BaseObject))
    Assert-True ($payload.Attributes.Count -eq 3)
    Assert-True (-not $fields.Invoke($null, @($payload.PSObject.BaseObject, 'Update', $true)))
}

$guard = Get-Method 'Security.ProtectedOperationScope' 'IsAuthorizedProtectedWrite'
$serialize = Get-Method 'Security.ProtectedOperationScope' 'SerializeScopePayload'
$deserialize = Get-Method 'Security.ProtectedOperationScope' 'DeserializeScopePayload'

function New-ScopePayload($target) {
    return $serialize.Invoke($null, @($target.PSObject.BaseObject))
}

function Copy-ScopeTarget($target) {
    return $deserialize.Invoke($null, @((New-ScopePayload $target)))
}

function New-NestedWriteContext($api, $message, $target, $executingUser) {
    $child = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
    $child.Stage = 20
    $child.IsInTransaction = $true
    $child.OrganizationId = $api.OrganizationId
    $child.CorrelationId = $api.CorrelationId
    $child.UserId = $executingUser
    $child.InitiatingUserId = $api.InitiatingUserId
    $child.PrimaryEntityName = $target.LogicalName
    $child.MessageName = $message
    $child.InputParameters['Target'] = $target

    $wrapper = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
    $wrapper.Stage = 30
    $wrapper.IsInTransaction = $true
    $wrapper.OrganizationId = $child.OrganizationId
    $wrapper.CorrelationId = $child.CorrelationId
    $wrapper.UserId = $child.UserId
    $wrapper.InitiatingUserId = $child.InitiatingUserId
    $wrapper.PrimaryEntityName = $child.PrimaryEntityName
    $wrapper.PrimaryEntityId = $target.Id
    $wrapper.MessageName = $message
    $wrapper.InputParameters['Target'] = $target
    $wrapper.ParentContext = $api
    $child.ParentContext = $wrapper
    return $child
}

function Test-ProtectedScope($context) {
    return $guard.Invoke($null, @($context.PSObject.BaseObject, $null, $null))
}

$bpfId = [Guid]::NewGuid()
$caller = [Guid]::NewGuid()
$writer = [Guid]::NewGuid()
$org = [Guid]::NewGuid()
$boundLead = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', [Guid]::NewGuid())
$createdOpportunity = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
$bpfPayload = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunitysalesprocess', $bpfId)
$bpfPayload.Attributes['bpf_vn_opportunityid'] = $createdOpportunity
$bpfPayload.Attributes['activestageid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('processstage', [Guid]::NewGuid())
$bpfPayload.Attributes['traversedpath'] = $bpfPayload.Attributes['activestageid'].Id.ToString('D')

$root = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
$root.Stage = 30
$root.IsInTransaction = $true
$root.OrganizationId = $org
$root.UserId = $caller
$root.InitiatingUserId = $caller
$root.CorrelationId = $correlation
$root.MessageName = 'vn_QualifyLead'
$root.InputParameters['Target'] = $boundLead
$root.SharedVariables['VN.Internal.QualificationWrite'] = New-ScopePayload $bpfPayload
$root.SharedVariables['VN.Internal.QualificationWriter'] = $writer
$root.SharedVariables['VN.Internal.QualificationMessage'] = 'Create'
$root.SharedVariables['VN.Internal.QualifiedOpportunity'] = $createdOpportunity.Id

$nested = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
$nested.ParentContext = $root
$nested.Stage = 20
$nested.IsInTransaction = $true
$nested.OrganizationId = $org
$nested.UserId = $writer
$nested.InitiatingUserId = $caller
$nested.CorrelationId = $correlation
$nested.PrimaryEntityName = $bpfPayload.LogicalName
$nested.MessageName = 'Create'

$bpfTarget = [Microsoft.Xrm.Sdk.Entity]::new($bpfPayload.LogicalName, $bpfId)
foreach ($attribute in $bpfPayload.Attributes) { $bpfTarget.Attributes[$attribute.Key] = $attribute.Value }
$bpfTarget.Attributes['businessprocessflowinstanceid'] = $bpfId
$bpfTarget.Attributes['createdon'] = [DateTime]::UtcNow
$nested.InputParameters['Target'] = $bpfTarget

Test-Case 'EXT10 authorizes a scoped BPF Create with platform columns' {
    Assert-True (Test-ProtectedScope $nested)
}
Test-Case 'EXT10 rejects a BPF Create with a changed authorized business value' {
    $bpfTarget.Attributes['traversedpath'] = [Guid]::NewGuid().ToString('D')
    try {
        Assert-True (-not (Test-ProtectedScope $nested))
    } finally {
        $bpfTarget.Attributes['traversedpath'] = $bpfPayload.Attributes['traversedpath']
    }
}
Test-Case 'EXT10 rejects a BPF Create with an unscoped executing user' {
    $nested.UserId = $caller
    try {
        Assert-True (-not (Test-ProtectedScope $nested))
    } finally {
        $nested.UserId = $writer
    }
}
Test-Case 'EXT10 rejects a direct BPF Create' {
    $nested.ParentContext = $null
    Assert-True (-not (Test-ProtectedScope $nested))
    $nested.ParentContext = $root
}

Test-Case 'EXT10 authorizes its explicit BPF Create through the same native request' {
    $child = New-NestedWriteContext $root 'Create' $bpfTarget $writer
    Assert-True (Test-ProtectedScope $child)
}

Test-Case 'EXT10 BPF Create requires the confirmed Opportunity even for the scoped internal writer' {
    $child = New-NestedWriteContext $root 'Create' $bpfTarget $writer
    $key = 'VN.Internal.QualifiedOpportunity'
    $root.SharedVariables.Remove($key) | Out-Null
    try {
        Assert-True (-not (Test-ProtectedScope $child))
        $root.SharedVariables[$key] = [Guid]::NewGuid()
        Assert-True (-not (Test-ProtectedScope $child))
        $root.SharedVariables[$key] = $createdOpportunity.Id
        Assert-True (Test-ProtectedScope $child)
    } finally {
        $root.SharedVariables[$key] = $createdOpportunity.Id
    }
}

$opportunityPayload = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $createdOpportunity.Id)
$opportunityPayload.Attributes['vn_originatinglead'] = $boundLead
$opportunityPayload.Attributes['vn_name'] = 'Test Opportunity'
$opportunityPayload.Attributes['vn_need'] = "Need with <markup>`r`nand & characters"
$opportunityPayload.Attributes['vn_expectedclosedate'] = [DateTime]::UtcNow.Date.AddDays(1)
$opportunityPayload.Attributes['vn_total'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]0)
$opportunityPayload.Attributes['ownerid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $caller)
$opportunityPayload.Attributes['processid'] = [Guid]::Empty
$expectedBusinessUnit = [Guid]::NewGuid()
$root.SharedVariables['VN.Internal.QualificationWrite'] = New-ScopePayload $opportunityPayload
$root.SharedVariables['VN.Internal.QualificationWriter'] = $caller
$root.SharedVariables['VN.Internal.QualificationBusinessUnit'] = $expectedBusinessUnit
$root.SharedVariables.Remove('VN.Internal.QualifiedOpportunity') | Out-Null

function New-OpportunityCreateContext {
    $target = Copy-ScopeTarget $opportunityPayload
    $target.Attributes['vn_opportunityid'] = $target.Id
    $target.Attributes['createdon'] = [DateTime]::UtcNow
    $target.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', $expectedBusinessUnit)
    $target.Attributes['timezoneruleversionnumber'] = [int]-1
    return New-NestedWriteContext $root 'Create' $target $caller
}

Test-Case 'EXT10 accepts the scoped Opportunity Create through its stage-30 native wrapper' {
    Assert-True (Test-ProtectedScope (New-OpportunityCreateContext))
}
Test-Case 'EXT10 requires the authoritatively selected records for a both-new Opportunity' {
    $key = 'VN.Internal.QualificationWrite'
    $previousScope = $root.SharedVariables[$key]
    $expected = Copy-ScopeTarget $opportunityPayload
    $expected.Attributes['vn_account'] = [Microsoft.Xrm.Sdk.EntityReference]::new('account', [Guid]::NewGuid())
    $expected.Attributes['vn_primarycontact'] = [Microsoft.Xrm.Sdk.EntityReference]::new('contact', [Guid]::NewGuid())
    $root.SharedVariables[$key] = New-ScopePayload $expected
    try {
        $child = New-OpportunityCreateContext
        $target = $child.InputParameters['Target']
        $target.Attributes['vn_account'] = $expected.Attributes['vn_account']
        $target.Attributes['vn_primarycontact'] = $expected.Attributes['vn_primarycontact']
        Assert-True (Test-ProtectedScope $child)

        $target.Attributes['vn_account'] = [Microsoft.Xrm.Sdk.EntityReference]::new('account', [Guid]::NewGuid())
        $target.Attributes['vn_primarycontact'] = [Microsoft.Xrm.Sdk.EntityReference]::new('contact', [Guid]::NewGuid())
        Assert-True (-not (Test-ProtectedScope $child))

        $target.Attributes['vn_account'] = $expected.Attributes['vn_account']
        $target.Attributes['vn_primarycontact'] = $expected.Attributes['vn_primarycontact']
        $root.SharedVariables.Remove($key) | Out-Null
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables[$key] = $previousScope
    }
}
Test-Case 'EXT10 serializes exact SDK payload types and multiline business text' {
    $copy = Copy-ScopeTarget $opportunityPayload
    Assert-True ($root.SharedVariables['VN.Internal.QualificationWrite'] -is [string])
    Assert-True ($copy.Id -eq $opportunityPayload.Id -and $copy.LogicalName -eq 'vn_opportunity')
    Assert-True ($copy.Attributes['vn_need'] -ceq $opportunityPayload.Attributes['vn_need'])
    Assert-True ($copy.Attributes['vn_expectedclosedate'] -eq $opportunityPayload.Attributes['vn_expectedclosedate'])
    Assert-True ($copy.Attributes['vn_total'] -is [Microsoft.Xrm.Sdk.Money] -and
        $copy.Attributes['vn_total'].Value -eq [decimal]0 -and
        $copy.Attributes['ownerid'].Id -eq $caller -and $copy.Attributes['processid'] -eq [Guid]::Empty)
}
Test-Case 'EXT10 accepts the string marker after an SDK execution-context round trip' {
    $child = New-OpportunityCreateContext
    $serializer = [Runtime.Serialization.DataContractSerializer]::new([Microsoft.Xrm.Sdk.RemoteExecutionContext])
    $stream = [System.IO.MemoryStream]::new()
    try {
        $serializer.WriteObject($stream, $child.PSObject.BaseObject)
        $stream.Position = 0
        $received = $serializer.ReadObject($stream)
        Assert-True ($received.ParentContext.ParentContext.SharedVariables['VN.Internal.QualificationWrite'] -is [string])
        Assert-True (Test-ProtectedScope $received)
    } finally {
        $stream.Dispose()
    }
}
Test-Case 'EXT10 denies direct Opportunity Create even when its own native wrapper exists' {
    $child = New-OpportunityCreateContext
    $child.ParentContext.ParentContext = $null
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'PL02 rejects a direct SDK Create with a supplied request ID and copied tag' {
    $child = New-OpportunityCreateContext
    $request = [Microsoft.Xrm.Sdk.Messages.CreateRequest]::new()
    $request.Target = $child.InputParameters['Target']
    $request.RequestId = [Guid]::NewGuid()
    $request.Parameters['tag'] = $root.SharedVariables['VN.Internal.QualificationWrite']
    $child.RequestId = $request.RequestId
    $child.ParentContext.RequestId = $request.RequestId
    $child.SharedVariables['tag'] = $request.Parameters['tag']
    $child.ParentContext.ParentContext = $null
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'PL02 ignores SDK metadata when a valid server scope exists and still requires that scope' {
    $child = New-OpportunityCreateContext
    $request = [Microsoft.Xrm.Sdk.Messages.CreateRequest]::new()
    $request.Target = $child.InputParameters['Target']
    $request.RequestId = [Guid]::NewGuid()
    $key = 'VN.Internal.QualificationWrite'
    $authorized = $root.SharedVariables[$key]
    $request.Parameters['tag'] = $authorized
    $child.RequestId = $request.RequestId
    $child.ParentContext.RequestId = $request.RequestId
    $child.SharedVariables['tag'] = $request.Parameters['tag']
    Assert-True (Test-ProtectedScope $child)

    $root.SharedVariables.Remove($key) | Out-Null
    try {
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables[$key] = $authorized
    }
}
Test-Case 'PL02 denies the technical writer for Opportunity Create even when it matches the scope writer' {
    $child = New-OpportunityCreateContext
    $child.UserId = $writer
    $child.ParentContext.UserId = $writer
    $key = 'VN.Internal.QualificationWriter'
    $root.SharedVariables[$key] = $writer
    try {
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables[$key] = $caller
    }
}
Test-Case 'EXT10 accepts only the expected native wrapper record' {
    $child = New-OpportunityCreateContext
    $child.ParentContext.PrimaryEntityId = [Guid]::NewGuid()
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 denies an unrelated native wrapper' {
    $child = New-OpportunityCreateContext
    $child.ParentContext.PrimaryEntityName = 'vn_lead'
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 denies a wrapper with the wrong correlation' {
    $child = New-OpportunityCreateContext
    $child.ParentContext.CorrelationId = [Guid]::NewGuid()
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 denies a wrapper with the wrong initiating user' {
    $child = New-OpportunityCreateContext
    $child.ParentContext.InitiatingUserId = [Guid]::NewGuid()
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 requires the marker on the real root' {
    $child = New-OpportunityCreateContext
    $authorized = $root.SharedVariables['VN.Internal.QualificationWrite']
    $child.ParentContext.SharedVariables['VN.Internal.QualificationWrite'] = $authorized
    $child.SharedVariables['VN.Internal.QualificationWrite'] = $authorized
    $root.SharedVariables['tag'] = $authorized
    $root.SharedVariables.Remove('VN.Internal.QualificationWrite') | Out-Null
    try {
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables['VN.Internal.QualificationWrite'] = $authorized
        $root.SharedVariables.Remove('tag') | Out-Null
    }
}
Test-Case 'EXT10 denies an unscoped BPF Create during the Opportunity Create' {
    $opportunityChild = New-OpportunityCreateContext
    $child = New-NestedWriteContext $opportunityChild.ParentContext 'Create' $bpfTarget $caller
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 denies unexpected writable Opportunity fields and mismatched primary ID echoes' {
    $child = New-OpportunityCreateContext
    $target = $child.InputParameters['Target']
    $target.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', [Guid]::NewGuid())
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes.Remove('owningbusinessunit') | Out-Null
    $target.Attributes['vn_opportunityid'] = [Guid]::NewGuid()
    Assert-True (-not (Test-ProtectedScope $child))
}
Test-Case 'EXT10 validates the echoed Opportunity timezone rule version' {
    $child = New-OpportunityCreateContext
    $target = $child.InputParameters['Target']
    $target.Attributes['timezoneruleversionnumber'] = [int]-2
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes['timezoneruleversionnumber'] = '1'
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes['timezoneruleversionnumber'] = [int]1
    Assert-True (Test-ProtectedScope $child)
}
Test-Case 'EXT10 requires a verified owning BU and rejects a same-ID wrong lookup type' {
    $child = New-OpportunityCreateContext
    $target = $child.InputParameters['Target']
    $target.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $expectedBusinessUnit)
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes.Remove('owningbusinessunit') | Out-Null
    $root.SharedVariables.Remove('VN.Internal.QualificationBusinessUnit') | Out-Null
    try {
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables['VN.Internal.QualificationBusinessUnit'] = $expectedBusinessUnit
    }
}
Test-Case 'EXT10 denies changed authorized Opportunity values and retains the original Money snapshot' {
    $child = New-OpportunityCreateContext
    $target = $child.InputParameters['Target']
    $target.Attributes['vn_name'] = 'Unexpected modification'
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes['vn_name'] = $opportunityPayload.Attributes['vn_name']
    $opportunityPayload.Attributes['vn_total'].Value = [decimal]9
    $target.Attributes['vn_total'] = $opportunityPayload.Attributes['vn_total']
    try {
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $opportunityPayload.Attributes['vn_total'].Value = [decimal]0
    }
}
Test-Case 'PL02 traces the parent and field mismatch without customer values' {
    Add-Type -ReferencedAssemblies (Join-Path $release 'Microsoft.Xrm.Sdk.dll') -TypeDefinition @'
public sealed class RegressionTracingService : Microsoft.Xrm.Sdk.ITracingService
{
    public string Transcript { get; private set; }

    public RegressionTracingService()
    {
        Transcript = "";
    }

    public void Trace(string format, params object[] args)
    {
        Transcript += string.Format(format, args) + System.Environment.NewLine;
    }
}
'@
    $child = New-OpportunityCreateContext
    $child.InputParameters['Target'].Attributes['vn_name'] = 'Private modified customer field'
    $trace = [RegressionTracingService]::new()
    Assert-True (-not $guard.Invoke($null, @($child.PSObject.BaseObject, $trace.PSObject.BaseObject, $null)))
    Assert-True ($trace.Transcript -match 'parent: message=Create' -and
        $trace.Transcript -match 'API ancestor: message=vn_QualifyLead' -and
        $trace.Transcript -match 'value mismatch for vn_name \(expected String, received String\)' -and
        $trace.Transcript.Contains($correlation.ToString()))
    Assert-True ($trace.Transcript -notmatch 'Private modified customer field|Test Opportunity')
}
Test-Case 'PL02 traces native EXT10 metadata without treating it as authorization' {
    $child = New-OpportunityCreateContext
    $native = $child.ParentContext
    $requestId = [Guid]::NewGuid()
    $extensionId = [Guid]::NewGuid()
    $native.RequestId = $requestId
    $child.RequestId = $requestId
    $oldExtension = $root.OwningExtension
    $root.OwningExtension = [Microsoft.Xrm.Sdk.EntityReference]::new('sdkmessageprocessingstep', $extensionId)
    $key = 'VN.Internal.QualificationWrite'
    $authorized = $root.SharedVariables[$key]
    try {
        Assert-True (Test-ProtectedScope $child)
        $root.SharedVariables.Remove($key) | Out-Null
        $trace = [RegressionTracingService]::new()
        Assert-True (-not $guard.Invoke($null, @($child.PSObject.BaseObject, $trace.PSObject.BaseObject, $null)))
        Assert-True ($trace.Transcript -match ('at receiving API ancestor.*extensionId=' + $extensionId))
        Assert-True ($trace.Transcript -match ('at receiving native wrapper.*requestId=' + $requestId))
        Assert-True ($trace.Transcript -match ('at receiving child.*requestId=' + $requestId))
        Assert-True ($trace.Transcript -notmatch 'Test Opportunity')
    } finally {
        $root.OwningExtension = $oldExtension
        $root.SharedVariables[$key] = $authorized
    }
}
Test-Case 'PL02 distinguishes absent, null, unsupported and malformed payload markers' {
    $child = New-OpportunityCreateContext
    $key = 'VN.Internal.QualificationWrite'
    $authorized = $root.SharedVariables[$key]
    $child.ParentContext.SharedVariables[$key] = $authorized
    $child.SharedVariables[$key] = $authorized
    try {
        $root.SharedVariables.Remove($key) | Out-Null
        $trace = [RegressionTracingService]::new()
        Assert-True (-not $guard.Invoke($null, @($child.PSObject.BaseObject, $trace.PSObject.BaseObject, $null)))
        if ($trace.Transcript -notmatch 'verified API root: VN\.Internal\.QualificationWrite present=False, type=\(absent\)' -or
            $trace.Transcript -notmatch 'native wrapper: VN\.Internal\.QualificationWrite present=True, type=String' -or
            $trace.Transcript -notmatch 'child: VN\.Internal\.QualificationWrite present=True, type=String') {
            throw "Unexpected absent-root marker diagnostics.`n$($trace.Transcript)"
        }

        $root.SharedVariables.Add($key, $null)
        Assert-True ($root.SharedVariables.Contains($key))
        $trace = [RegressionTracingService]::new()
        Assert-True (-not $guard.Invoke($null, @($child.PSObject.BaseObject, $trace.PSObject.BaseObject, $null)))
        if ($trace.Transcript -notmatch 'verified API root: VN\.Internal\.QualificationWrite present=True, type=null') {
            throw "Unexpected null marker diagnostics.`n$($trace.Transcript)"
        }

        $root.SharedVariables[$key] = $opportunityPayload
        Assert-True (-not (Test-ProtectedScope $child))
        $root.SharedVariables[$key] = '<invalid'
        Assert-True (-not (Test-ProtectedScope $child))
    } finally {
        $root.SharedVariables[$key] = $authorized
    }
}
Test-Case 'EXT10 requires explicit default BPF suppression on Opportunity Create' {
    $child = New-OpportunityCreateContext
    $target = $child.InputParameters['Target']
    $target.Attributes.Remove('processid') | Out-Null
    Assert-True (-not (Test-ProtectedScope $child))
    $target.Attributes['processid'] = [Guid]::NewGuid()
    Assert-True (-not (Test-ProtectedScope $child))
}

Test-Case 'EXT10 authorizes a matching split Lead completion through its Update wrapper' {
    $leadPayload = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $boundLead.Id)
    $leadPayload.Attributes['vn_account'] = [Microsoft.Xrm.Sdk.EntityReference]::new('account', $accountId)
    $leadPayload.Attributes['vn_contact'] = [Microsoft.Xrm.Sdk.EntityReference]::new('contact', $contactId)
    $leadPayload.Attributes['vn_opportunity'] = $createdOpportunity
    $leadPayload.Attributes['vn_qualifiedon'] = [DateTime]::UtcNow
    $leadPayload.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $leadPayload.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000002)
    $root.SharedVariables['VN.Internal.QualifiedOpportunity'] = $createdOpportunity.Id
    $root.SharedVariables['VN.Internal.QualificationWrite'] = New-ScopePayload $leadPayload
    $root.SharedVariables['VN.Internal.QualificationMessage'] = 'Update'
    $partial = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $boundLead.Id)
    $partial.Attributes['statecode'] = $leadPayload.Attributes['statecode']
    $partial.Attributes['statuscode'] = $leadPayload.Attributes['statuscode']
    $child = New-NestedWriteContext $root 'Update' $partial $caller
    Assert-True (Test-ProtectedScope $child)
    $partial.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    Assert-True (-not (Test-ProtectedScope $child))
}

function Get-QualificationCandidateId($execution, [Guid]$leadId, [string]$purpose) {
    $lead = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', $leadId)
    $readData = Get-Method 'CustomApi.QualificationData' 'ReadFirstAttempt'
    $data = $readData.Invoke($null, @($execution.PSObject.BaseObject, $lead.PSObject.BaseObject, $null, $null))
    return $data.GetType().GetMethod('GetCreatedRecordId').Invoke($data, @($execution.PSObject.BaseObject, $purpose))
}

$qualificationRoot = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
$qualificationRoot.Stage = 30
$qualificationRoot.MessageName = 'vn_QualifyLead'
$qualificationRoot.OrganizationId = $org
$qualificationRoot.CorrelationId = $correlation
$qualificationRoot.InitiatingUserId = $caller
$qualificationRoot.UserId = $caller
$qualificationRoot.IsInTransaction = $true
$qualificationRoot.InputParameters['Target'] = $boundLead
$qualificationRoot.InputParameters['ExpectedRowVersion'] = '42'
$qualificationRoot.InputParameters['OpportunityName'] = 'Qualification Test'
$qualificationRoot.InputParameters['ExpectedCloseDate'] = [DateTime]::UtcNow.Date.AddDays(1)

Test-Case 'EXT10 candidate IDs are stable and separated by record purpose and invocation' {
    $purposes = @('account', 'contact', 'vn_opportunity', 'vn_opportunitysalesprocess')
    $ids = @($purposes | ForEach-Object { Get-QualificationCandidateId $qualificationRoot $boundLead.Id $_ })
    Assert-True (@($ids | Sort-Object -Unique).Count -eq 4)
    Assert-True ($ids[2] -eq (Get-QualificationCandidateId $qualificationRoot $boundLead.Id 'vn_opportunity'))
    Assert-True ($ids[2] -ne (Get-QualificationCandidateId $qualificationRoot ([Guid]::NewGuid()) 'vn_opportunity'))
    $qualificationRoot.CorrelationId = [Guid]::NewGuid()
    try {
        Assert-True ($ids[2] -ne (Get-QualificationCandidateId $qualificationRoot $boundLead.Id 'vn_opportunity'))
    } finally {
        $qualificationRoot.CorrelationId = $correlation
    }
}

$predicted = Copy-ScopeTarget $opportunityPayload
$predicted.Id = Get-QualificationCandidateId $qualificationRoot $boundLead.Id 'vn_opportunity'
$predicted.Attributes['vn_account'] = [Microsoft.Xrm.Sdk.EntityReference]::new(
    'account', (Get-QualificationCandidateId $qualificationRoot $boundLead.Id 'account'))
$predicted.Attributes['vn_primarycontact'] = [Microsoft.Xrm.Sdk.EntityReference]::new(
    'contact', (Get-QualificationCandidateId $qualificationRoot $boundLead.Id 'contact'))

Test-Case 'EXT10 denies a correctly predicted child and customer IDs without server authorization' {
    $child = New-NestedWriteContext $qualificationRoot 'Create' $predicted $caller
    Assert-True (-not (Test-ProtectedScope $child))
    $child.ParentContext.ParentContext = $null
    Assert-True (-not (Test-ProtectedScope $child))
}

Test-Case 'EXT10 keeps the Lead RowVersion check independent of predictable record IDs' {
    $leadVersion = Get-Method 'Infrastructure.TransactionCoordinator' 'ValidateRowVersion'
    $staleLead = [Microsoft.Xrm.Sdk.Entity]::new('vn_lead', $boundLead.Id)
    $staleLead.RowVersion = '42'
    Assert-CrmError 'CRM021' {
        $leadVersion.Invoke($null, @($staleLead.PSObject.BaseObject, '41', $correlation))
    }
}

Test-Case 'EXT10 propagates a native Create collision and does not publish the result' {
    $references = @(
        (Join-Path $release 'Microsoft.Xrm.Sdk.dll'),
        [Runtime.Serialization.DataContractSerializer].Assembly.Location
    )
    Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

public sealed class QualificationCreateCollisionProbe : IServiceProvider, IOrganizationServiceFactory, IOrganizationService
{
    private readonly RemoteExecutionContext root;
    private readonly Guid existingId;

    public QualificationCreateCollisionProbe(RemoteExecutionContext root, Guid existingId)
    {
        this.root = root;
        this.existingId = existingId;
    }

    public Guid RequestedId { get; private set; }
    public Guid? NativeRequestId { get; private set; }

    public object GetService(Type type)
    {
        if (type == typeof(IPluginExecutionContext))
            return root;
        return type == typeof(IOrganizationServiceFactory) ? this : null;
    }

    public IOrganizationService CreateOrganizationService(Guid? userId)
    {
        if (userId != root.InitiatingUserId)
            throw new InvalidOperationException("Expected the initiating user service.");
        return this;
    }

    public Guid Create(Entity entity)
    {
        RequestedId = entity.Id;
        if (entity.Id == existingId)
            throw new InvalidOperationException("Simulated native primary key collision.");
        return entity.Id;
    }

    public Entity Retrieve(string name, Guid id, ColumnSet columns) { throw new NotSupportedException(); }
    public EntityCollection RetrieveMultiple(QueryBase query) { throw new NotSupportedException(); }
    public OrganizationResponse Execute(OrganizationRequest request)
    {
        var create = request as Microsoft.Xrm.Sdk.Messages.CreateRequest;
        if (create == null)
            throw new NotSupportedException();

        NativeRequestId = create.RequestId;
        var response = new Microsoft.Xrm.Sdk.Messages.CreateResponse();
        response.Results["id"] = Create(create.Target);
        return response;
    }
    public void Update(Entity entity) { throw new NotSupportedException(); }
    public void Delete(string name, Guid id) { throw new NotSupportedException(); }
    public void Associate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) { throw new NotSupportedException(); }
    public void Disassociate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) { throw new NotSupportedException(); }
}
'@
    $fixture = [QualificationCreateCollisionProbe]::new($qualificationRoot, $predicted.Id)
    $contextType = $assembly.GetType('vn_crm.s.Infrastructure.PluginContext', $true)
    $plugin = [Activator]::CreateInstance($contextType, @($fixture.PSObject.BaseObject))
    $create = Get-Method 'Security.ProtectedOperationScope' 'CreateQualifiedOpportunity'
    $bu = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', $expectedBusinessUnit)
    Assert-CrmError 'Simulated native primary key collision' {
        $create.Invoke($null, @($plugin.PSObject.BaseObject, $predicted.PSObject.BaseObject, $bu.PSObject.BaseObject))
    }
    Assert-True ($fixture.RequestedId -eq $predicted.Id)
    Assert-True ($null -ne $fixture.NativeRequestId -and $fixture.NativeRequestId -ne [Guid]::Empty)
    Assert-True (-not $qualificationRoot.SharedVariables.Contains('VN.Internal.QualificationWrite'))
    Assert-True (-not $qualificationRoot.SharedVariables.Contains('VN.Internal.QualifiedOpportunity'))

    $success = [QualificationCreateCollisionProbe]::new($qualificationRoot, [Guid]::NewGuid())
    $plugin = [Activator]::CreateInstance($contextType, @($success.PSObject.BaseObject))
    try {
        $result = $create.Invoke($null, @($plugin.PSObject.BaseObject, $predicted.PSObject.BaseObject, $bu.PSObject.BaseObject))
        Assert-True ($result.Id -eq $predicted.Id)
        Assert-True ($qualificationRoot.SharedVariables['VN.Internal.QualifiedOpportunity'] -eq $predicted.Id)
    } finally {
        $qualificationRoot.SharedVariables.Remove('VN.Internal.QualifiedOpportunity') | Out-Null
    }
}


Add-Type -ReferencedAssemblies $leadProbeReferences -TypeDefinition @'
using System;
using System.Collections.Generic;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

public sealed class NativeQualificationProbe : IServiceProvider, IOrganizationServiceFactory, IOrganizationService, ITracingService
{
    private Guid? serviceUser;
    public Guid? BpfCreateServiceUser { get; private set; }
    public Guid ExplicitSalesCaller { get; set; }
    public int ExplicitSalesServiceRequests { get; private set; }
    public int WhoAmICalls { get; private set; }
    public int BpfCreates { get; private set; }
    public Exception BpfCreateFault { get; set; }
    public readonly Dictionary<string, Guid> Configuration = new Dictionary<string, Guid>();
    public readonly Dictionary<Guid, Entity> Rows = new Dictionary<Guid, Entity>();
    public readonly Entity Process = new Entity("workflow", Guid.NewGuid());
    public readonly Entity Stage = new Entity("processstage", Guid.NewGuid());
    public readonly List<string> TraceLines = new List<string>();
    public RemoteExecutionContext Context { get; set; }
    public bool HasRole { get; set; }
    public Guid InaccessibleRecord { get; set; }
    public bool DenyStepRead { get; set; }
    public bool HasCompetingQualificationStep { get; set; }
    public string DropLeadResultField { get; set; }
    public int LeadUpdateCount { get; private set; }
    public IPlugin TransitionGuard { get; set; }
    public EntityCollection TransitionStages { get; set; }
    public Guid TransitionBpfId { get; set; }
    public Guid TransitionLineId { get; set; }
    public bool FailBpfUpdate { get; set; }
    public Exception TransitionBpfSdkFault { get; set; }
    public bool FailTransitionBpfDiagnostic { get; set; }
    public string DropTransitionField { get; set; }
    public string TransitionApprovalAmount { get; set; }
    public readonly AttributeCollection TransitionCommercialEchoes = new AttributeCollection();
    public bool RejectTransitionCallbackStatus { get; set; }
    public readonly List<string> TransitionWrites = new List<string>();
    private readonly Guid readPrivilege = Guid.NewGuid();
    private readonly Guid writePrivilege = Guid.NewGuid();

    private static Microsoft.Xrm.Sdk.Metadata.SecurityPrivilegeMetadata MakePrivilege(Guid id,
        Microsoft.Xrm.Sdk.Metadata.PrivilegeType privilegeType)
    {
        var type = typeof(Microsoft.Xrm.Sdk.Metadata.SecurityPrivilegeMetadata);
        var row = (Microsoft.Xrm.Sdk.Metadata.SecurityPrivilegeMetadata)
            System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        type.GetProperty("PrivilegeId").SetValue(row, id, null);
        type.GetProperty("PrivilegeType").SetValue(row, privilegeType, null);
        return row;
    }

    public object GetService(Type type)
    {
        if (type == typeof(IPluginExecutionContext))
            return Context;
        if (type == typeof(IOrganizationServiceFactory) || type == typeof(ITracingService))
            return this;
        return null;
    }

    public IOrganizationService CreateOrganizationService(Guid? userId)
    {
        if (TransitionGuard == null && userId != Context.InitiatingUserId && userId != Configuration["vn_InternalWriterId"] &&
            (ExplicitSalesCaller == Guid.Empty || userId != ExplicitSalesCaller))
            throw new InvalidOperationException("Unexpected service user.");
        if (ExplicitSalesCaller != Guid.Empty && userId == ExplicitSalesCaller)
            ExplicitSalesServiceRequests++;
        serviceUser = userId;
        return this;
    }

    public Entity Retrieve(string table, Guid id, ColumnSet columns)
    {
        if (DenyStepRead && table == "sdkmessageprocessingstep")
            throw new InvalidOperationException("Simulated missing registration Read privilege.");

        Entity row;
        if (!Rows.TryGetValue(id, out row) || row.LogicalName != table)
            throw new InvalidOperationException("Missing fixture row for " + table);
        return row;
    }

    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        var expression = (QueryExpression)query;
        var rows = new EntityCollection();
        switch (expression.EntityName)
        {
            case "role":
                var roleUser = (Guid)expression.LinkEntities[0].LinkCriteria.Conditions[0].Values[0];
                if (ExplicitSalesCaller != Guid.Empty && (serviceUser != ExplicitSalesCaller || roleUser != ExplicitSalesCaller))
                    throw new InvalidOperationException("Expected the verified caller for this role lookup.");
                var wanted = (Guid)expression.Criteria.Conditions[0].Values[0];
                if (HasRole && wanted == Configuration["vn_SalesRepRoleId"])
                    rows.Entities.Add(new Entity("role", wanted));
                break;
            case "sdkmessageprocessingstep":
                if (expression.TopCount != 1 || expression.Criteria.Conditions.Count != 3)
                    throw new InvalidOperationException("Expected a bounded competing-step query.");
                if (HasCompetingQualificationStep)
                    rows.Entities.Add(new Entity("sdkmessageprocessingstep", Guid.NewGuid()));
                break;
            case "vn_opportunitysalesprocess":
                rows.Entities.Add(Rows[TransitionBpfId]);
                break;
            case "vn_opportunityline":
                if (serviceUser != Configuration["vn_IntegrityReaderId"])
                    throw new InvalidOperationException("Line totals require the integrity reader.");
                if (TransitionLineId != Guid.Empty)
                    rows.Entities.Add(Rows[TransitionLineId]);
                break;
            case "workflow":
                rows.Entities.Add(Process);
                break;
            case "processstage":
                rows.Entities.Add(Stage);
                break;
            default:
                throw new NotSupportedException(expression.EntityName);
        }
        return rows;
    }

    public OrganizationResponse Execute(OrganizationRequest request)
    {
        if (request is WhoAmIRequest)
        {
            WhoAmICalls++;
            var identity = new WhoAmIResponse();
            identity.Results["UserId"] = Context.InitiatingUserId;
            identity.Results["OrganizationId"] = Context.OrganizationId;
            return identity;
        }

        if (request.RequestName == "RetrieveEnvironmentVariableValue")
        {
            var result = new OrganizationResponse();
            string name = (string)request["DefinitionSchemaName"];
            result.Results["Value"] = name == "vn_ApprovalAmount" ? TransitionApprovalAmount :
                name == "vn_ApprovalDiscount" ? "15" : Configuration[name].ToString("D");
            return result;
        }

        if (request is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest)
        {
            var metadata = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata();
            metadata.GetType().GetProperty("Privileges").SetValue(metadata, new[] {
                MakePrivilege(readPrivilege, Microsoft.Xrm.Sdk.Metadata.PrivilegeType.Read),
                MakePrivilege(writePrivilege, Microsoft.Xrm.Sdk.Metadata.PrivilegeType.Write)
            }, null);
            var result = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
            result.Results["EntityMetadata"] = metadata;
            return result;
        }

        var privileges = request as RetrieveUserPrivilegesRequest;
        if (privileges != null && privileges.UserId == serviceUser)
        {
            var result = new RetrieveUserPrivilegesResponse();
            result.Results["RolePrivileges"] = new[] {
                new RolePrivilege { PrivilegeId = readPrivilege }, new RolePrivilege { PrivilegeId = writePrivilege }
            };
            return result;
        }

        var activePath = request as RetrieveActivePathRequest;
        if (activePath != null && activePath.ProcessInstanceId == TransitionBpfId)
        {
            var result = new RetrieveActivePathResponse();
            result.Results["ProcessStages"] = TransitionStages;
            return result;
        }

        var update = request as Microsoft.Xrm.Sdk.Messages.UpdateRequest;
        if (update != null && update.Target.LogicalName == "vn_opportunity")
        {
            if (update.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                update.Target.RowVersion != Rows[update.Target.Id].RowVersion)
                throw new InvalidOperationException("Expected the original conditional Opportunity Update.");
            DispatchTransition(update.Target);
            return new Microsoft.Xrm.Sdk.Messages.UpdateResponse();
        }
        if (update != null && update.Target.LogicalName == "vn_lead")
        {
            if (serviceUser != Context.InitiatingUserId || !Context.IsInTransaction ||
                update.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                update.Target.RowVersion != "42")
                throw new InvalidOperationException("Expected the original conditional transactional Lead Update.");

            LeadUpdateCount++;
            var saved = new Entity(update.Target.LogicalName, update.Target.Id);
            foreach (var field in update.Target.Attributes)
                if (field.Key != DropLeadResultField)
                    saved[field.Key] = field.Value;
            Rows[saved.Id] = saved;
            return new Microsoft.Xrm.Sdk.Messages.UpdateResponse();
        }

        var access = request as RetrievePrincipalAccessRequest;
        Guid expectedCaller = ExplicitSalesCaller == Guid.Empty ? Context.InitiatingUserId : ExplicitSalesCaller;
        if (access != null && access.Principal.Id == expectedCaller && serviceUser == expectedCaller)
        {
            var result = new RetrievePrincipalAccessResponse();
            result.Results["AccessRights"] = access.Target.Id == InaccessibleRecord ? 0 :
                AccessRights.ReadAccess | AccessRights.WriteAccess | AccessRights.AppendAccess | AccessRights.AppendToAccess;
            return result;
        }

        throw new InvalidOperationException("Unexpected SDK request: " + request.RequestName);
    }

    public void Trace(string format, params object[] args)
    {
        if (FailTransitionBpfDiagnostic && format.StartsWith("EXT11 BPF Update SDK call failed.", StringComparison.Ordinal))
            throw new InvalidOperationException("Simulated diagnostic sink failure.");
        TraceLines.Add(string.Format(format, args));
    }
    public Guid Create(Entity entity)
    {
        if (entity.LogicalName != "vn_opportunitysalesprocess")
            throw new NotSupportedException();

        BpfCreateServiceUser = serviceUser;
        BpfCreates++;
        if (BpfCreateFault != null)
            throw BpfCreateFault;
        return entity.Id;
    }
    public void Update(Entity entity)
    {
        if (TransitionGuard == null)
            throw new NotSupportedException();

        DispatchTransition(entity);
    }

    public void RunTransition(IPlugin handler)
    {
        var snapshot = new Dictionary<Guid, Entity>();
        foreach (var row in Rows)
            snapshot[row.Key] = CopyRow(row.Value);
        try
        {
            handler.Execute(this);
        }
        catch
        {
            // In-memory model of SDK transaction rollback. Hosted rollback is a separate gate.
            foreach (var row in snapshot)
                Rows[row.Key] = row.Value;
            throw;
        }
    }

    private static Entity CopyRow(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var field in source.Attributes)
            copy[field.Key] = field.Value;
        return copy;
    }

    private void DispatchTransition(Entity requested)
    {
        var root = Context;
        Guid writer = serviceUser.Value;
        bool bpf = requested.LogicalName == "vn_opportunitysalesprocess";
        if (writer != (bpf ? Configuration["vn_InternalWriterId"] : root.InitiatingUserId))
            throw new InvalidOperationException("The issuing service used the wrong identity.");
        if (bpf && TransitionBpfSdkFault != null)
            throw TransitionBpfSdkFault;

        Guid initiator = bpf ? writer : root.InitiatingUserId;
        var ancestor = new RemoteExecutionContext
        {
            Stage = 30, IsInTransaction = true, MessageName = root.MessageName,
            PrimaryEntityName = root.PrimaryEntityName, PrimaryEntityId = root.PrimaryEntityId,
            OwningExtension = root.OwningExtension, OrganizationId = root.OrganizationId,
            CorrelationId = root.CorrelationId, InitiatingUserId = initiator, UserId = root.UserId
        };
        foreach (var parameter in root.InputParameters)
            ancestor.InputParameters.Add(parameter.Key, parameter.Value);

        var target = CopyRow(requested);
        target.RowVersion = null;
        target["modifiedby"] = new EntityReference("systemuser", writer);
        target["modifiedon"] = DateTime.UtcNow;
        if (bpf)
        {
            target["activestagestartedon"] = DateTime.UtcNow.AddMinutes(-5);
            target["businessprocessflowinstanceid"] = target.Id;
            target["modifiedonbehalfby"] = new EntityReference("systemuser", root.UserId);
            target["timezoneruleversionnumber"] = 0;
            target["utcconversiontimezonecode"] = -1;
        }
        else
        {
            target["vn_opportunityid"] = target.Id;
            if (requested.Contains("vn_actualclosedate"))
            {
                target["modifiedonbehalfby"] = null;
                foreach (var echo in TransitionCommercialEchoes)
                    target[echo.Key] = echo.Value;
            }
        }
        var wrapper = new RemoteExecutionContext
        {
            Stage = 30, IsInTransaction = true, MessageName = "Update", PrimaryEntityName = target.LogicalName,
            PrimaryEntityId = target.Id, OrganizationId = root.OrganizationId, CorrelationId = root.CorrelationId,
            InitiatingUserId = initiator, UserId = writer, ParentContext = ancestor
        };
        wrapper.InputParameters["Target"] = target;
        var child = new RemoteExecutionContext
        {
            Stage = 20, Depth = 2, IsInTransaction = true, MessageName = "Update", PrimaryEntityName = target.LogicalName,
            PrimaryEntityId = target.Id, OrganizationId = root.OrganizationId, CorrelationId = root.CorrelationId,
            InitiatingUserId = initiator, UserId = writer, ParentContext = wrapper
        };
        child.InputParameters["Target"] = target;
        child.PreEntityImages["PreImage"] = CopyRow(Rows[target.Id]);

        try
        {
            Context = child;
            TransitionGuard.Execute(this);
            if (target.Contains("statecode"))
            {
                child.MessageName = "SetStateDynamicEntity";
                child.ParentContext = ancestor;
                child.InputParameters.Clear();
                child.InputParameters["EntityMoniker"] = target.ToEntityReference();
                child.InputParameters["State"] = target["statecode"];
                child.InputParameters["Status"] = RejectTransitionCallbackStatus
                    ? new OptionSetValue(-1)
                    : target["statuscode"];
                TransitionGuard.Execute(this);
            }
            if (bpf && FailBpfUpdate)
                throw new InvalidOperationException("Simulated BPF write failure after stage Update.");

            var saved = CopyRow(Rows[target.Id]);
            foreach (var field in target.Attributes)
                if (field.Key != DropTransitionField)
                    saved[field.Key] = field.Value;
            saved.RowVersion = (long.Parse(saved.RowVersion) + 1).ToString();
            Rows[saved.Id] = saved;
            TransitionWrites.Add(bpf ? "BPF" : target.Contains("vn_commandsequence") ? "Latch" :
                target.Contains("statecode") ? "Outcome" : "Commercial");
        }
        finally
        {
            Context = root;
        }
    }
    public void Delete(string table, Guid id) { throw new NotSupportedException(); }
    public void Associate(string table, Guid id, Relationship relation, EntityReferenceCollection targets) { throw new NotSupportedException(); }
    public void Disassociate(string table, Guid id, Relationship relation, EntityReferenceCollection targets) { throw new NotSupportedException(); }
}
'@

function New-QualificationRow($probe, [string]$table, [Guid]$id, $attributes) {
    $row = [Microsoft.Xrm.Sdk.Entity]::new($table, $id)
    foreach ($field in $attributes.Keys) { $row.Attributes[$field] = $attributes[$field] }
    $probe.Rows[$id] = $row
    return $row
}

function New-NativeQualificationFixture([string]$selection = 'BothNew') {
    $probe = [NativeQualificationProbe]::new()
    $probe.HasRole = $true
    $probe.Process.Attributes['name'] = 'Opportunity Sales Process'
    foreach ($key in @('SalesRepRoleId', 'SalesManagerRoleId', 'SalesAdministratorRoleId', 'SalesABusinessUnitId',
        'SalesBBusinessUnitId', 'InternalWriterId', 'IntegrityReaderId', 'AutomationWorkerId')) {
        $probe.Configuration["vn_$key"] = [Guid]::NewGuid()
    }

    $root = [Microsoft.Xrm.Sdk.RemoteExecutionContext]::new()
    $root.Stage = 30
    $root.MessageName = 'vn_QualifyLead'
    $root.PrimaryEntityName = 'vn_lead'
    $root.OrganizationId = [Guid]::NewGuid()
    $root.CorrelationId = [Guid]::NewGuid()
    $root.IsInTransaction = $true
    $root.InitiatingUserId = [Guid]::NewGuid()
    $root.UserId = $root.InitiatingUserId
    $root.InputParameters['Target'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', [Guid]::NewGuid())
    $root.InputParameters['ExpectedRowVersion'] = '42'
    $root.InputParameters['OpportunityName'] = 'Fixture Opportunity'
    $root.InputParameters['ExpectedCloseDate'] = [DateTime]::UtcNow.Date.AddDays(2)
    $selectedAccountId = $null
    $selectedContactId = $null
    if ($selection -ne 'BothNew') {
        $selectedAccountId = [Guid]::NewGuid()
        $root.InputParameters['ExistingAccountId'] = $selectedAccountId
    }
    if ($selection -eq 'BothExisting') {
        $selectedContactId = [Guid]::NewGuid()
        $root.InputParameters['ExistingContactId'] = $selectedContactId
    }

    $readData = Get-Method 'CustomApi.QualificationData' 'ReadFirstAttempt'
    $leadRef = $root.InputParameters['Target']
    $data = $readData.Invoke($null, @($root.PSObject.BaseObject, $leadRef.PSObject.BaseObject, $selectedAccountId, $selectedContactId))
    $dataType = $data.GetType()
    $idMethod = $dataType.GetMethod('GetCreatedRecordId')
    $opportunityId = $idMethod.Invoke($data, @($root.PSObject.BaseObject, 'vn_opportunity'))
    $bpfId = $idMethod.Invoke($data, @($root.PSObject.BaseObject, 'vn_opportunitysalesprocess'))
    $accountId = if ($null -ne $selectedAccountId) { $selectedAccountId } else { $idMethod.Invoke($data, @($root.PSObject.BaseObject, 'account')) }
    $contactId = if ($null -ne $selectedContactId) { $selectedContactId } else { $idMethod.Invoke($data, @($root.PSObject.BaseObject, 'contact')) }
    $bu = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', $probe.Configuration['vn_SalesABusinessUnitId'])
    $currency = [Microsoft.Xrm.Sdk.EntityReference]::new('transactioncurrency', [Guid]::NewGuid())
    $owner = (New-QualificationRow $probe 'systemuser' $root.InitiatingUserId @{ isdisabled = $false; businessunitid = $bu }).ToEntityReference()
    New-QualificationRow $probe 'systemuser' $probe.Configuration['vn_InternalWriterId'] @{ isdisabled = $false } | Out-Null
    New-QualificationRow $probe 'organization' $root.OrganizationId @{ basecurrencyid = $currency } | Out-Null
    $active = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
    $lead = New-QualificationRow $probe 'vn_lead' $leadRef.Id @{
        statecode = $active
        statuscode = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
        ownerid = $owner
        owningbusinessunit = $bu
        transactioncurrencyid = $currency
        vn_name = 'Lead topic'
        vn_lastname = 'Prospect'
        vn_source = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000000)
        vn_rating = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
        vn_email = 'prospect@example.com'
        vn_companyname = 'Prospective company'
        vn_need = 'Required qualification information'
        vn_nextstep = 'Schedule next meeting'
        vn_nextfollowupdate = [DateTime]::UtcNow.Date.AddDays(1)
    }
    $lead.RowVersion = '42'
    $account = New-QualificationRow $probe 'account' $accountId @{
        statecode = $active; ownerid = $owner; owningbusinessunit = $bu; transactioncurrencyid = $currency
    }
    $contact = New-QualificationRow $probe 'contact' $contactId @{
        statecode = $active; ownerid = $owner; owningbusinessunit = $bu; parentcustomerid = $account.ToEntityReference()
    }
    if ($null -eq $selectedAccountId) { $account.Attributes['primarycontactid'] = $contact.ToEntityReference() }
    $sdkMessage = New-QualificationRow $probe 'sdkmessage' ([Guid]::NewGuid()) @{ name = 'vn_QualifyLead' }
    $assemblyName = $assembly.GetName()
    $sdkAssembly = New-QualificationRow $probe 'pluginassembly' ([Guid]::NewGuid()) @{
        name = $assemblyName.Name
        version = $assemblyName.Version.ToString()
        publickeytoken = [BitConverter]::ToString($assemblyName.GetPublicKeyToken()).Replace('-', '').ToLowerInvariant()
    }
    $handler = New-QualificationRow $probe 'plugintype' ([Guid]::NewGuid()) @{
        typename = 'vn_crm.s.CustomApi.QualifyLead'; pluginassemblyid = $sdkAssembly.ToEntityReference()
    }
    $step = New-QualificationRow $probe 'sdkmessageprocessingstep' ([Guid]::NewGuid()) @{
        sdkmessageid = $sdkMessage.ToEntityReference()
        eventhandler = $handler.ToEntityReference()
        stage = [Microsoft.Xrm.Sdk.OptionSetValue]::new(30)
        mode = $active
        statecode = $active
    }
    $root.OwningExtension = $step.ToEntityReference()

    $opportunity = $dataType.GetMethod('BuildOpportunity').Invoke($data, @(
        $lead.PSObject.BaseObject, $account.ToEntityReference(), $contact.ToEntityReference(),
        $owner.PSObject.BaseObject, $currency.PSObject.BaseObject, $root.CorrelationId))
    $opportunity.Id = $opportunityId
    $opportunity.Attributes['owningbusinessunit'] = $bu
    $opportunity.Attributes['timezoneruleversionnumber'] = [int]-1
    $opportunity.Attributes['vn_opportunityid'] = $opportunityId
    $create = New-NestedWriteContext $root 'Create' $opportunity $root.InitiatingUserId
    $probe.Context = $create
    return @{ Probe = $probe; Root = $root; Lead = $lead; Account = $account; Contact = $contact;
        Opportunity = $opportunity; BpfId = $bpfId; Data = $data; Handler = $handler; Assembly = $sdkAssembly;
        Create = $create }
}

function Invoke-NativeQualificationGuard($fixture, $context) {
    $context.Depth = 2
    $fixture.Probe.Context = $context
    $executeLeadGuard.Invoke($leadGuard, @($fixture.Probe.PSObject.BaseObject)) | Out-Null
}

function Complete-NativeFixture($fixture) {
    Invoke-NativeQualificationGuard $fixture $fixture.Create
    $probe = $fixture.Probe
    $opportunity = $fixture.Opportunity
    Assert-True ($opportunity.Attributes.Contains('vn_stageenteredon'))
    Assert-True ($opportunity.Attributes['vn_stageenteredon'] -eq $opportunity.Attributes['vn_lastprogresson'])
    $probe.Rows[$opportunity.Id] = $opportunity
    $buildBpf = Get-Method 'Infrastructure.OpportunityProcessService' 'BuildInitialInstance'
    $bpf = $buildBpf.Invoke($null, @($opportunity.ToEntityReference(), $fixture.BpfId, $probe.Stage.Id))
    return $bpf
}

foreach ($selection in @('BothNew', 'ExistingAccount', 'BothExisting')) {
    Test-Case "EXT10 authorizes the markerless Opportunity, BPF and Lead path for $selection" {
        $fixture = New-NativeQualificationFixture $selection
        $bpf = Complete-NativeFixture $fixture
        $writer = $fixture.Probe.Configuration['vn_InternalWriterId']
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Create' $bpf $writer)
        $fixture.Probe.Rows[$bpf.Id] = $bpf
        $leadUpdate = $fixture.Data.GetType().GetMethod('BuildQualifiedLeadUpdate').Invoke($fixture.Data, @(
            $fixture.Account.ToEntityReference(), $fixture.Contact.ToEntityReference(),
            $fixture.Opportunity.ToEntityReference(), $fixture.Opportunity.Attributes['vn_stageenteredon']))
        $splitLifecycle = Copy-ScopeTarget $leadUpdate
        $splitBusiness = Copy-ScopeTarget $leadUpdate
        foreach ($field in @('vn_account', 'vn_contact', 'vn_opportunity', 'vn_qualifiedon')) {
            $splitLifecycle.Attributes.Remove($field) | Out-Null
        }
        foreach ($field in @('statecode', 'statuscode')) { $splitBusiness.Attributes.Remove($field) | Out-Null }
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Update' $splitBusiness $fixture.Root.InitiatingUserId)
        $fixture.Lead.RowVersion = '43'
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Update' $splitLifecycle $fixture.Root.InitiatingUserId)
        $accepted = @($fixture.Probe.TraceLines -match 'accepted verified native EXT10')
        if ($accepted.Count -ne 4) { throw "Expected four verified dispatch traces. Observed $($accepted.Count)." }
    }
}

Test-Case 'PL02 rejects markerless qualification through an unrelated handler or assembly' {
    $fixture = New-NativeQualificationFixture
    $fixture.Handler.Attributes['typename'] = 'Other.MainOperation'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.QualifyLead'
    $fixture.Assembly.Attributes['publickeytoken'] = 'ffffffffffffffff'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 fails closed without readable registration metadata' {
    $fixture = New-NativeQualificationFixture
    $fixture.Probe.DenyStepRead = $true
    Assert-CrmError 'missing registration Read privilege' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects forged tags and predicted IDs on a direct native Create' {
    $fixture = New-NativeQualificationFixture
    $fixture.Create.ParentContext.ParentContext = $null
    $fixture.Create.SharedVariables['tag'] = 'vn_QualifyLead'
    $fixture.Create.ParentContext.OwningExtension = $fixture.Root.OwningExtension
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects markerless qualification by a caller without the sales role' {
    $fixture = New-NativeQualificationFixture
    $fixture.Probe.HasRole = $false
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects native qualification by a configured technical initiator' {
    $fixture = New-NativeQualificationFixture
    $fixture.Probe.Configuration['vn_AutomationWorkerId'] = $fixture.Root.InitiatingUserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects markerless qualification with stale Lead RowVersion' {
    $fixture = New-NativeQualificationFixture
    $fixture.Lead.RowVersion = '43'
    Assert-CrmError 'CRM021' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects caller without access to the selected Contact' {
    $fixture = New-NativeQualificationFixture 'BothExisting'
    $fixture.Probe.InaccessibleRecord = $fixture.Contact.Id
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects substituted native customer IDs and business values' {
    $fixture = New-NativeQualificationFixture 'BothExisting'
    $fixture.Opportunity.Attributes['vn_primarycontact'] = [Microsoft.Xrm.Sdk.EntityReference]::new('contact', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
    $fixture.Opportunity.Attributes['vn_primarycontact'] = $fixture.Contact.ToEntityReference()
    $fixture.Opportunity.Attributes['vn_need'] = 'Unauthorized replacement'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects markerless BPF by the caller and rejects a changed BPF parent by the writer' {
    $fixture = New-NativeQualificationFixture
    $bpf = Complete-NativeFixture $fixture
    Assert-CrmError 'CRM006' {
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Create' $bpf $fixture.Root.InitiatingUserId)
    }
    $bpf.Attributes['bpf_vn_opportunityid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' {
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Create' $bpf $fixture.Probe.Configuration['vn_InternalWriterId'])
    }
}

Test-Case 'PL02 rejects an unexpected protected field and mismatched platform ownership echo' {
    $fixture = New-NativeQualificationFixture
    $fixture.Opportunity.Attributes['vn_currentapprovalrequest'] = $null
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
    $fixture.Opportunity.Attributes.Remove('vn_currentapprovalrequest') | Out-Null
    $fixture.Opportunity.Attributes['owningbusinessunit'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'PL02 rejects substituted Lead links after a valid markerless Opportunity and BPF dispatch' {
    $fixture = New-NativeQualificationFixture
    $bpf = Complete-NativeFixture $fixture
    Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Create' $bpf $fixture.Probe.Configuration['vn_InternalWriterId'])
    $fixture.Probe.Rows[$bpf.Id] = $bpf
    $leadUpdate = $fixture.Data.GetType().GetMethod('BuildQualifiedLeadUpdate').Invoke($fixture.Data, @(
        $fixture.Account.ToEntityReference(), $fixture.Contact.ToEntityReference(),
        $fixture.Opportunity.ToEntityReference(), $fixture.Opportunity.Attributes['vn_stageenteredon']))
    $leadUpdate.Attributes['vn_opportunity'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' {
        Invoke-NativeQualificationGuard $fixture (New-NestedWriteContext $fixture.Root 'Update' $leadUpdate $fixture.Root.InitiatingUserId)
    }
}


function New-BpfDispatchFixture {
    $fixture = New-NativeQualificationFixture
    $fixture['Bpf'] = Complete-NativeFixture $fixture
    $fixture.Root.SharedVariables['VN.Internal.QualifiedOpportunity'] = $fixture.Opportunity.Id
    $fixture.Probe.Context = $fixture.Root
    $fixture['WriterId'] = $fixture.Probe.Configuration['vn_InternalWriterId']
    $contextType = $assembly.GetType('vn_crm.s.Infrastructure.PluginContext', $true)
    $fixture['Plugin'] = [Activator]::CreateInstance($contextType, @($fixture.Probe.PSObject.BaseObject))
    $getWriter = Get-Method 'Infrastructure.OpportunityProcessService' 'GetInternalWriterService'
    $fixture['WriterService'] = $getWriter.Invoke($null, @($fixture.Plugin.PSObject.BaseObject, $fixture.WriterId, $null))
    return $fixture
}

function Invoke-BpfDispatch($fixture) {
    $dispatch = Get-Method 'Security.ProtectedOperationScope' 'CreateQualificationBpf'
    $dispatch.Invoke($null, @($fixture.Plugin.PSObject.BaseObject, $fixture.Bpf.PSObject.BaseObject,
        $fixture.Opportunity.ToEntityReference(), $fixture.WriterId, $fixture.WriterService.PSObject.BaseObject))
}

Test-Case 'EXT10 dispatches BPF Create through the Internal Writer service without relying on WhoAmI' {
    $fixture = New-BpfDispatchFixture
    Invoke-BpfDispatch $fixture
    Assert-True ($fixture.Probe.WhoAmICalls -eq 0)
    Assert-True ($fixture.Probe.BpfCreates -eq 1)
    Assert-True ($fixture.Probe.BpfCreateServiceUser -eq $fixture.WriterId)
    Assert-True (-not $fixture.Root.SharedVariables.Contains('VN.Internal.QualificationWrite'))
}

Test-Case 'PL02 accepts the configured Writer from native BPF Create and confirms the identity in trace' {
    $fixture = New-NativeQualificationFixture
    $bpf = Complete-NativeFixture $fixture
    $writer = $fixture.Probe.Configuration['vn_InternalWriterId']
    $context = New-NestedWriteContext $fixture.Root 'Create' $bpf $writer
    Invoke-NativeQualificationGuard $fixture $context
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('WriterMatches=True; ExecutingUserIsInitiator=False'))
    Assert-True ($traces.Contains('accepted verified native EXT10 Create vn_opportunitysalesprocess'))
    Assert-True ($fixture.Probe.WhoAmICalls -eq 0)
}

Test-Case 'PL02 rejects BPF Create when the native writer or organization disagrees with the verified dispatch' {
    $fixture = New-NativeQualificationFixture
    $bpf = Complete-NativeFixture $fixture
    $writer = $fixture.Probe.Configuration['vn_InternalWriterId']
    $context = New-NestedWriteContext $fixture.Root 'Create' $bpf $fixture.Root.InitiatingUserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('WriterMatches=False; ExecutingUserIsInitiator=True'))

    $context = New-NestedWriteContext $fixture.Root 'Create' $bpf $writer
    $context.ParentContext.UserId = $fixture.Root.InitiatingUserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $context.ParentContext.UserId = $writer
    $context.ParentContext.OrganizationId = [Guid]::NewGuid()
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
}

function New-LiveBpfIdentityFixture {
    $fixture = New-NativeQualificationFixture
    $fixture['Bpf'] = Complete-NativeFixture $fixture
    $fixture['WriterId'] = $fixture.Probe.Configuration['vn_InternalWriterId']
    $fixture['SalesCallerId'] = $fixture.Root.UserId
    $fixture.Root.PrimaryEntityName = 'vn_lead'
    $fixture.Root.PrimaryEntityId = $fixture.Lead.Id
    $fixture.Opportunity.Attributes['createdby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.SalesCallerId)
    $fixture.Root.InitiatingUserId = $fixture.WriterId
    $fixture.Probe.ExplicitSalesCaller = $fixture.SalesCallerId
    $fixture['BpfContext'] = New-NestedWriteContext $fixture.Root 'Create' $fixture.Bpf $fixture.WriterId
    return $fixture
}

Test-Case 'EXT10 accepts live BPF identity projection with a verified sales caller and creator' {
    $fixture = New-LiveBpfIdentityFixture
    $context = $fixture.BpfContext
    Assert-True ($fixture.Root.UserId -ne $fixture.Root.InitiatingUserId)
    Assert-True ($context.UserId -eq $context.InitiatingUserId)
    Assert-True ($fixture.Root.SharedVariables.Count -eq 0)
    Invoke-NativeQualificationGuard $fixture $context
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('WriterMatches=True; ExecutingUserIsInitiator=True'))
    Assert-True ($traces.Contains('OpportunityMatches=True; CreatorPresent=True; CreatorMatchesAncestor=True'))
    Assert-True ($traces.Contains('accepted verified native EXT10 Create vn_opportunitysalesprocess'))
    Assert-True ($fixture.Probe.ExplicitSalesServiceRequests -gt 0)
}

Test-Case 'EXT10 rejects absent or mismatched Opportunity creator evidence before assuming the sales identity' {
    $fixture = New-LiveBpfIdentityFixture
    foreach ($creator in @($null, [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.WriterId),
        [Microsoft.Xrm.Sdk.EntityReference]::new('team', $fixture.SalesCallerId))) {
        $fixture.Opportunity.Attributes['createdby'] = $creator
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    }
    Assert-True ($fixture.Probe.ExplicitSalesServiceRequests -eq 0)
}

Test-Case 'EXT10 rejects a technical identity as the recovered sales caller' {
    $fixture = New-LiveBpfIdentityFixture
    $worker = $fixture.Probe.Configuration['vn_AutomationWorkerId']
    $fixture.Root.UserId = $worker
    $fixture.Opportunity.Attributes['createdby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $worker)
    Assert-CrmError 'authorized sales user' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    Assert-True ($fixture.Probe.ExplicitSalesServiceRequests -eq 0)
}

Test-Case 'EXT10 enforces caller role and Opportunity access independently of the configured writer' {
    $fixture = New-LiveBpfIdentityFixture
    $fixture.Probe.HasRole = $false
    Assert-CrmError 'outside the permitted sales scope' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }

    $fixture = New-LiveBpfIdentityFixture
    $fixture.Probe.InaccessibleRecord = $fixture.Opportunity.Id
    Assert-CrmError 'requested record operation is not authorized' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
}

Test-Case 'EXT10 caller recovery rejects the wrong writer, handler and direct BPF Create' {
    $fixture = New-LiveBpfIdentityFixture
    $wrongWriter = New-NestedWriteContext $fixture.Root 'Create' $fixture.Bpf $fixture.SalesCallerId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $wrongWriter }
    $requestsBefore = $fixture.Probe.ExplicitSalesServiceRequests
    $fixture.Handler.Attributes['typename'] = 'Other.MainOperation'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    $fixture.BpfContext.ParentContext.ParentContext = $null
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    Assert-True ($fixture.Probe.ExplicitSalesServiceRequests -eq $requestsBefore)
}

Test-Case 'EXT10 caller recovery rejects substituted Opportunity or BPF payload' {
    $fixture = New-LiveBpfIdentityFixture
    $fixture.Opportunity.Attributes['vn_originatinglead'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    $fixture.Opportunity.Attributes['vn_originatinglead'] = $fixture.Lead.ToEntityReference()
    $fixture.Bpf.Attributes['traversedpath'] = [Guid]::NewGuid().ToString()
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
}

function New-LeadCompletionEchoFixture {
    $fixture = New-LiveBpfIdentityFixture
    Invoke-NativeQualificationGuard $fixture $fixture.BpfContext
    $fixture.Probe.Rows[$fixture.Bpf.Id] = $fixture.Bpf

    $fixture.Root.InitiatingUserId = $fixture.SalesCallerId
    $fixture.Probe.ExplicitSalesCaller = [Guid]::Empty
    $update = $fixture.Data.GetType().GetMethod('BuildQualifiedLeadUpdate').Invoke($fixture.Data, @(
        $fixture.Account.ToEntityReference(), $fixture.Contact.ToEntityReference(),
        $fixture.Opportunity.ToEntityReference(), $fixture.Opportunity.Attributes['vn_stageenteredon']))
    $update.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.SalesCallerId)
    $update.Attributes['modifiedon'] = [DateTime]::UtcNow
    $update.Attributes['modifiedonbehalfby'] = $null
    $update.Attributes['timezoneruleversionnumber'] = [int]0
    $update.Attributes['vn_leadid'] = $update.Id
    $fixture['Update'] = $update
    $fixture['UpdateContext'] = New-NestedWriteContext $fixture.Root 'Update' $update $fixture.SalesCallerId
    $fixture.UpdateContext.PreEntityImages['PreImage'] = $fixture.Lead
    return $fixture
}

Test-Case 'EXT10 accepts the live Lead completion envelope and excludes writable timezone metadata' {
    $fixture = New-LeadCompletionEchoFixture
    Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext
    Assert-True (-not $fixture.Update.Attributes.Contains('timezoneruleversionnumber'))
    Assert-True ($fixture.Update.Attributes['vn_opportunity'].Id -eq $fixture.Opportunity.Id)
    Assert-True ($fixture.Update.RowVersion -eq '42')
}

Test-Case 'PL02 rejects invalid timezone metadata on the protected Lead Update' {
    $fixture = New-LeadCompletionEchoFixture
    foreach ($invalid in @([int]-2, '0', $null)) {
        $fixture.Update.Attributes['timezoneruleversionnumber'] = $invalid
        Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext }
        Assert-True ($fixture.Update.Attributes.Contains('timezoneruleversionnumber'))
    }
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('EXT10 Lead Update timezoneruleversionnumber has an invalid type or range'))
}

Test-Case 'PL02 still denies direct and changed Lead completion writes with valid timezone metadata' {
    $fixture = New-LeadCompletionEchoFixture
    $fixture.Update.Attributes['vn_contact'] = [Microsoft.Xrm.Sdk.EntityReference]::new('contact', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext }
    Assert-True ($fixture.Update.Attributes.Contains('timezoneruleversionnumber'))

    $fixture.Update.Attributes['vn_contact'] = $fixture.Contact.ToEntityReference()
    $fixture.UpdateContext.ParentContext = $null
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext }
}

Test-Case 'PL02 denies direct BPF process and stage relationship changes in either direction' {
    $fixture = New-NativeQualificationFixture
    foreach ($peer in @($fixture.Probe.Process.ToEntityReference(), $fixture.Probe.Stage.ToEntityReference())) {
        $bpf = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunitysalesprocess', $fixture.BpfId)
        foreach ($message in @('Associate', 'Disassociate')) {
            foreach ($reverse in @($false, $true)) {
                $target = if ($reverse) { $peer } else { $bpf }
                $related = if ($reverse) { $bpf } else { $peer }
                $context = New-NestedWriteContext $fixture.Root $message $target $fixture.Root.InitiatingUserId
                $context.ParentContext = $null
                $context.InputParameters['Relationship'] = [Microsoft.Xrm.Sdk.Relationship]::new(
                    $(if ($peer.LogicalName -eq 'workflow') { 'lk_vn_opportunitysalesprocess_processid' } else { 'lk_vn_opportunitysalesprocess_activestageid' }))
                $peers = [Microsoft.Xrm.Sdk.EntityReferenceCollection]::new()
                $peers.Add($related)
                $context.InputParameters['RelatedEntities'] = $peers
                Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
            }
        }
    }
}

function New-QualificationStateCallback($fixture, [string]$message = 'SetStateDynamicEntity') {
    $lead = $fixture.Lead.ToEntityReference()
    $callback = New-NestedWriteContext $fixture.Root $message $lead $fixture.SalesCallerId
    $callback.ParentContext = $fixture.UpdateContext.ParentContext
    $callback.InputParameters.Remove('Target') | Out-Null
    $callback.InputParameters['EntityMoniker'] = $lead
    $callback.InputParameters['State'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $callback.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($qualifiedLeadStatus)
    return $callback
}

Test-Case 'PL02 accepts a Lead state callback that proves the verified EXT10 Update' {
    $fixture = New-LeadCompletionEchoFixture
    Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext
    $callback = New-QualificationStateCallback $fixture
    Invoke-NativeQualificationGuard $fixture $callback
    Assert-True ((($fixture.Probe.TraceLines -join [Environment]::NewLine)).Contains('accepted verified EXT10 lifecycle callback'))
}

Test-Case 'PL02 accepts the observed SetStateDynamicEntity callback with immediate EXT10 parent' {
    $fixture = New-LeadCompletionEchoFixture
    Invoke-NativeQualificationGuard $fixture $fixture.UpdateContext
    $callback = New-QualificationStateCallback $fixture
    $callback.ParentContext = $fixture.Root
    Assert-True ($callback.ParentContext.MessageName -eq 'vn_QualifyLead')
    Assert-True ($callback.ParentContext.SharedVariables.Count -eq 0)
    Invoke-NativeQualificationGuard $fixture $callback
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('accepted verified EXT10 lifecycle callback SetStateDynamicEntity via direct API parent'))
}

Test-Case 'PL02 rejects a direct API-parent callback with unverified provenance or mismatched outcome' {
    $fixture = New-LeadCompletionEchoFixture
    $callback = New-QualificationStateCallback $fixture
    $callback.ParentContext = $fixture.Root
    $fixture.Probe.HasCompetingQualificationStep = $true
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $fixture.Probe.HasCompetingQualificationStep = $false

    $fixture.Handler.Attributes['typename'] = 'Other.MainOperation'
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.QualifyLead'

    $callback.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($qualifiedLeadStatus)

    $callback.InputParameters['EntityMoniker'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.InputParameters['EntityMoniker'] = $fixture.Lead.ToEntityReference()

    $callback.CorrelationId = [Guid]::NewGuid()
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.CorrelationId = $fixture.Root.CorrelationId

    $callback.MessageName = 'SetState'
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
}

Test-Case 'PL02 rejects a direct callback without the expected BPF and caller access' {
    $fixture = New-LeadCompletionEchoFixture
    $callback = New-QualificationStateCallback $fixture
    $callback.ParentContext = $fixture.Root
    $fixture.Bpf.Attributes['bpf_vn_opportunityid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }

    $fixture.Bpf.Attributes['bpf_vn_opportunityid'] = $fixture.Opportunity.ToEntityReference()
    $fixture.Probe.InaccessibleRecord = $fixture.Contact.Id
    Assert-CrmError 'requested record operation is not authorized' { Invoke-NativeQualificationGuard $fixture $callback }
}

function Invoke-ConditionalLeadCompletion($fixture) {
    $fixture.Probe.Context = $fixture.Root
    $fixture.Root.SharedVariables['VN.Internal.QualifiedOpportunity'] = $fixture.Opportunity.Id
    $contextType = $assembly.GetType('vn_crm.s.Infrastructure.PluginContext', $true)
    $plugin = [Activator]::CreateInstance($contextType, @($fixture.Probe.PSObject.BaseObject))
    $finish = Get-Method 'Security.ProtectedOperationScope' 'CompleteLeadQualification'
    $bu = $fixture.Lead.Attributes['owningbusinessunit']
    $finish.Invoke($null, @($plugin.PSObject.BaseObject, $fixture.Update.PSObject.BaseObject, $bu.PSObject.BaseObject))
}

Test-Case 'EXT10 Lead completion uses the original conditional Update and verifies the exact saved result' {
    $fixture = New-LeadCompletionEchoFixture
    $fixture.Update = $fixture.Data.GetType().GetMethod('BuildQualifiedLeadUpdate').Invoke($fixture.Data, @(
        $fixture.Account.ToEntityReference(), $fixture.Contact.ToEntityReference(),
        $fixture.Opportunity.ToEntityReference(), $fixture.Opportunity.Attributes['vn_stageenteredon']))
    Invoke-ConditionalLeadCompletion $fixture
    Assert-True ($fixture.Probe.LeadUpdateCount -eq 1)
    Assert-True ((($fixture.Probe.TraceLines -join [Environment]::NewLine)).Contains('EXT10 verified Lead qualification postcondition before commit'))
}

Test-Case 'EXT10 propagates a failed final Lead postcondition and clears the write scope' {
    foreach ($field in @('statecode', 'statuscode', 'vn_account', 'vn_contact', 'vn_opportunity', 'vn_qualifiedon')) {
        $fixture = New-LeadCompletionEchoFixture
        $fixture.Update = $fixture.Data.GetType().GetMethod('BuildQualifiedLeadUpdate').Invoke($fixture.Data, @(
            $fixture.Account.ToEntityReference(), $fixture.Contact.ToEntityReference(),
            $fixture.Opportunity.ToEntityReference(), $fixture.Opportunity.Attributes['vn_stageenteredon']))
        $fixture.Probe.DropLeadResultField = $field
        Assert-CrmError 'saved Lead does not match' { Invoke-ConditionalLeadCompletion $fixture }
        Assert-True ($fixture.Probe.LeadUpdateCount -eq 1)
        Assert-True (-not $fixture.Root.SharedVariables.Contains('VN.Internal.QualificationWrite'))
        Assert-True ($fixture.Root.OutputParameters.Count -eq 0)
    }
}

Test-Case 'PL02 rejects both direct legacy state messages on all five protected tables' {
    $fixture = New-LeadCompletionEchoFixture
    $codes = @{
        vn_lead = 'CRM005'
        vn_opportunity = 'CRM006'
        vn_opportunityline = 'CRM010'
        vn_approvalrequest = 'CRM013'
        vn_opportunitysalesprocess = 'CRM006'
    }
    foreach ($message in @('SetState', 'SetStateDynamicEntity')) {
        foreach ($table in $codes.Keys) {
            $callback = New-QualificationStateCallback $fixture $message
            $callback.ParentContext = $null
            $callback.PrimaryEntityName = $table
            $callback.InputParameters['EntityMoniker'] = [Microsoft.Xrm.Sdk.EntityReference]::new($table, [Guid]::NewGuid())
            Assert-CrmError $codes[$table] { Invoke-NativeQualificationGuard $fixture $callback }
        }
    }
}

Test-Case 'PL02 rejects a Lead lifecycle callback without the authorized Update and its evidence' {
    $fixture = New-LeadCompletionEchoFixture
    $callback = New-QualificationStateCallback $fixture
    $callback.ParentContext = $fixture.Create.ParentContext
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }

    $callback.ParentContext = $fixture.UpdateContext.ParentContext
    $callback.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($qualifiedLeadStatus)

    $callback.InputParameters['EntityMoniker'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_lead', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.InputParameters['EntityMoniker'] = $fixture.Lead.ToEntityReference()

    $callback.CorrelationId = [Guid]::NewGuid()
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.CorrelationId = $fixture.Root.CorrelationId

    $callback.IsInTransaction = $false
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $callback.IsInTransaction = $true

    $fixture.Update.RowVersion = '39'
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $fixture.Update.RowVersion = '42'

    $fixture.Handler.Attributes['typename'] = 'Other.MainOperation'
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.QualifyLead'

    $fixture.Update.Attributes['vn_opportunity'] = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
}

Test-Case 'PL02 only follows a native state wrapper when the bound operation agrees' {
    $fixture = New-LeadCompletionEchoFixture
    $callback = New-QualificationStateCallback $fixture 'SetState'
    $wrapper = New-QualificationStateCallback $fixture
    $wrapper.Stage = 30
    $callback.ParentContext = $wrapper

    Invoke-NativeQualificationGuard $fixture $callback
    $wrapper.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($contactedLeadStatus)
    Assert-CrmError 'CRM005' { Invoke-NativeQualificationGuard $fixture $callback }
}

function New-BpfAncestorFixture {
    $fixture = New-NativeQualificationFixture
    $fixture['Bpf'] = Complete-NativeFixture $fixture
    $fixture['WriterId'] = $fixture.Probe.Configuration['vn_InternalWriterId']
    # The real API started as caller. The broker's receiving ancestor has a different UserId.
    $fixture.Root.UserId = [Guid]::NewGuid()
    $fixture['BpfContext'] = New-NestedWriteContext $fixture.Root 'Create' $fixture.Bpf $fixture.WriterId
    return $fixture
}

Test-Case 'EXT10 verifies the actual BPF writer when the API ancestor execution identity differs' {
    $fixture = New-BpfAncestorFixture
    Invoke-NativeQualificationGuard $fixture $fixture.BpfContext
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('AncestorUserIsInitiator=False'))
    Assert-True ($traces.Contains('WriterMatches=True; ExecutingUserIsInitiator=False'))
    Assert-True ($traces.Contains('accepted verified native EXT10 Create vn_opportunitysalesprocess'))
}

Test-Case 'The BPF ancestor exception never accepts a sales user as BPF writer or permits an Opportunity Create' {
    $fixture = New-BpfAncestorFixture
    $context = New-NestedWriteContext $fixture.Root 'Create' $fixture.Bpf $fixture.Root.InitiatingUserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.Create }
}

Test-Case 'The BPF ancestor exception requires the registered root and the same native wrapper' {
    $fixture = New-BpfAncestorFixture
    $fixture.Handler.Attributes['typename'] = 'Other.MainOperation'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.QualifyLead'
    $step = $fixture.Probe.Rows[$fixture.Root.OwningExtension.Id]
    $step.Attributes['impersonatinguserid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.WriterId)
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    $step.Attributes.Remove('impersonatinguserid') | Out-Null
    $fixture.BpfContext.ParentContext = $fixture.Root
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
}

Test-Case 'The BPF ancestor exception rejects a different initiating user or unrelated API root' {
    $fixture = New-BpfAncestorFixture
    $original = $fixture.Root.InitiatingUserId
    $fixture.Root.InitiatingUserId = [Guid]::NewGuid()
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
    $fixture.Root.InitiatingUserId = $original
    $fixture.Root.MessageName = 'OtherAction'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
}

Test-Case 'A native BPF with observed broker echoes keeps only verified relationships and canonical defaults' {
    $fixture = New-BpfAncestorFixture
    $bpf = $fixture.Bpf
    $bpf.Attributes['processid'] = $fixture.Probe.Process.ToEntityReference()
    $bpf.Attributes['organizationid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('organization', $fixture.Root.OrganizationId)
    $bpf.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
    $bpf.Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $bpf.Attributes['timezoneruleversionnumber'] = [int]-1
    $bpf.Attributes['utcconversiontimezonecode'] = [int]-1
    $bpf.Attributes['businessprocessflowinstanceid'] = $bpf.Id
    $bpf.Attributes['bpf_name'] = 'Broker default name'
    $bpf.Attributes['activestagestartedon'] = [DateTime]::UtcNow
    $bpf.Attributes['createdon'] = [DateTime]::UtcNow
    Invoke-NativeQualificationGuard $fixture $fixture.BpfContext
    Assert-True ($bpf.Attributes['bpf_name'] -eq $fixture.Probe.Process.Attributes['name'])
    Assert-True ($bpf.Attributes['activestagestartedon'] -eq $fixture.Opportunity.Attributes['vn_stageenteredon'])
}

Test-Case 'The BPF echo verifier denies a substituted process, organization, lifecycle and unknown fields' {
    $fixture = New-BpfAncestorFixture
    $bpf = $fixture.Bpf
    $invalidValues = @{
        processid = [Microsoft.Xrm.Sdk.EntityReference]::new('workflow', [Guid]::NewGuid())
        organizationid = [Microsoft.Xrm.Sdk.EntityReference]::new('organization', [Guid]::NewGuid())
        statecode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
        statuscode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(2)
        timezoneruleversionnumber = [int]-2
        utcconversiontimezonecode = [int]-2
        unknownfield = 'unapproved'
    }
    $bpf.Attributes['bpf_name'] = 'Broker default name'
    foreach ($field in $invalidValues.Keys) {
        $bpf.Attributes[$field] = $invalidValues[$field]
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $fixture.BpfContext }
        Assert-True ($bpf.Attributes['bpf_name'] -eq 'Broker default name')
        $bpf.Attributes.Remove($field) | Out-Null
    }
}

Test-Case 'EXT10 traces a nested BPF privilege fault and rethrows the exact SDK exception' {
    $fixture = New-BpfDispatchFixture
    $outer = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
    $outer.ErrorCode = -2147220970
    $fault = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
    $fault.ErrorCode = -2147220960
    $fault.ActivityId = [Guid]::NewGuid()
    $fault.Message = "Principal user (Id=$($fixture.WriterId), type=8), is missing 'prvAppendToProcessStage' privilege (Id=$([Guid]::NewGuid())) on OTC=4724 for entity 'processstage' (LocalizedName='Sensitive display label')."
    $outer.InnerFault = $fault
    $fixture.Probe.BpfCreateFault = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($outer)
    $failed = $false
    try {
        Invoke-BpfDispatch $fixture
    } catch {
        $failed = $true
        Assert-True ([object]::ReferenceEquals($_.Exception.InnerException, $fixture.Probe.BpfCreateFault))
    }

    Assert-True $failed
    Assert-True ($fixture.Probe.BpfCreates -eq 1)
    Assert-True (-not $fixture.Root.SharedVariables.Contains('VN.Internal.QualificationWrite'))
    Assert-True ($fixture.Root.OutputParameters.Count -eq 0)
    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('0x80040220'))
    Assert-True ($traces.Contains('prvAppendToProcessStage'))
    Assert-True ($traces.Contains('checked principal=configured Internal Writer'))
    Assert-True ($traces.Contains('affected table=processstage; OTC=4724'))
    Assert-True ($traces.Contains($fault.ActivityId.ToString()))
    Assert-True (-not $traces.Contains($fixture.WriterId.ToString()))
    Assert-True (-not $traces.Contains('Sensitive display label'))
}

Test-Case 'EXT10 reads structured BPF fault fields and distinguishes the initiating caller from the writer' {
    $fixture = New-BpfDispatchFixture
    $fault = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
    $fault.ErrorCode = -2147220960
    $fault.Message = 'Permission denied.'
    $fault.ErrorDetails['PrivilegeName'] = 'prvCreatevn_opportunitysalesprocess'
    $fault.ErrorDetails['PrincipalId'] = $fixture.Root.InitiatingUserId
    $fault.ErrorDetails['EntityLogicalName'] = 'vn_opportunitysalesprocess'
    $fault.ErrorDetails['ObjectTypeCode'] = [int]12345
    $fixture.Probe.BpfCreateFault = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($fault)
    try { Invoke-BpfDispatch $fixture } catch {
        Assert-True ([object]::ReferenceEquals($_.Exception.InnerException, $fixture.Probe.BpfCreateFault))
    }

    $traces = $fixture.Probe.TraceLines -join [Environment]::NewLine
    Assert-True ($traces.Contains('missing privilege=prvCreatevn_opportunitysalesprocess; checked principal=initiating caller; affected table=vn_opportunitysalesprocess; OTC=12345'))
    Assert-True (-not $traces.Contains($fixture.Root.InitiatingUserId.ToString()))
}

$price = Get-Method 'Domain.PricingService' 'CalculateLine'
Test-Case 'Pricing accepts the maximum unit price' {
    $priced = $price.Invoke($null, @([decimal]1, [decimal]1000000, [decimal]0, [decimal]30, $correlation))
    Assert-True ($priced.Net -eq [decimal]1000000)
}
Test-Case 'Pricing rejects a missing unit price' {
    Assert-CrmError 'CRM008.*price' { $price.Invoke($null, @([decimal]1, $null, [decimal]0, [decimal]30, $correlation)) }
}
Test-Case 'Pricing rejects a unit price above the maximum' {
    Assert-CrmError 'CRM008.*price' {
        $price.Invoke($null, @([decimal]1, [decimal]1000000.0001, [decimal]0, [decimal]30, $correlation))
    }
}

$classify = Get-Method 'Common.CrmExeption' 'FromApiFailure'
$original = [Guid]::NewGuid()
$business = "CRM012: Approval is required.$([char]10)Correlation ID: $original"
$appError = [Microsoft.Xrm.Sdk.InvalidPluginExecutionException]::new($business)
Test-Case 'Error mapper preserves a direct CRM fault and correlation' {
    $mapped = $classify.Invoke($null, @($appError.PSObject.BaseObject, $correlation, $null, 'Safe fallback'))
    Assert-True ($mapped.Message -eq $business)
}

$fault = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
$fault.InnerFault = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
$fault.InnerFault.Message = $business
$wrapped = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($fault)
Test-Case 'Error mapper preserves a nested CRM fault and correlation' {
    $mapped = $classify.Invoke($null, @($wrapped.PSObject.BaseObject, $correlation, $null, 'Safe fallback'))
    Assert-True ($mapped.Message -eq $business)
}

$fault.InnerFault.Message = 'Untrusted SDK details'
$fault.InnerFault.ErrorCode = -2147088254
Test-Case 'Error mapper translates a nested stale-version fault to CRM021' {
    $mapped = $classify.Invoke($null, @($wrapped.PSObject.BaseObject, $correlation, $null, 'Safe fallback'))
    Assert-True ($mapped.Message -match 'CRM021' -and $mapped.Message.Contains($correlation.ToString()))
}
$fault.InnerFault.ErrorCode = -1
Test-Case 'Error mapper sanitizes an unexpected SDK fault' {
    $mapped = $classify.Invoke($null, @($wrapped.PSObject.BaseObject, $correlation, $null, 'Safe fallback'))
    Assert-True ($mapped.Message -match 'CRM006: Safe fallback' -and $mapped.Message -notmatch 'Untrusted SDK details')
}


$transitionHandler = $assembly.CreateInstance('vn_crm.s.CustomApi.TransitionOpportunity')
$runTransitionMethod = [NativeQualificationProbe].GetMethod('RunTransition')

function New-TransitionFixture([string]$command = 'Advance') {
    $fixture = New-NativeQualificationFixture
    $probe = $fixture.Probe
    $api = $fixture.Root
    $deal = $fixture.Opportunity
    $step = $probe.Rows[$api.OwningExtension.Id]
    $probe.Rows[$step.Attributes['sdkmessageid'].Id].Attributes['name'] = 'vn_TransitionOpportunity'
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.TransitionOpportunity'
    $api.MessageName = 'vn_TransitionOpportunity'
    $api.PrimaryEntityName = 'vn_opportunity'
    $api.PrimaryEntityId = $deal.Id
    $api.InputParameters.Clear()
    $api.InputParameters['Target'] = $deal.ToEntityReference()
    $api.InputParameters['Command'] = $command
    $api.InputParameters['ExpectedRowVersion'] = 'W/"42"'
    if ($command -ne 'Advance') {
        $api.InputParameters['Comments'] = '  Fixture close comments  '
        $api.InputParameters['ActualCloseDate'] = [DateTime]::UtcNow.Date
        if ($command -eq 'Lost') { $api.InputParameters['LossReason'] = [int]100000000 }
    }

    $probe.Context = $api
    $probe.TransitionGuard = $leadGuard
    $probe.ExplicitSalesCaller = $api.InitiatingUserId
    $probe.TransitionApprovalAmount = '5000'
    $deal.RowVersion = '42'
    $deal.Attributes['createdon'] = [DateTime]::UtcNow.AddDays(-3)
    $deal.Attributes['vn_decisionmaker'] = 'Fixture decision maker'
    $deal.Attributes['vn_proposalsummary'] = 'Fixture proposal'
    $deal.Attributes['vn_stageenteredon'] = [DateTime]::UtcNow.AddDays(-1)
    $deal.Attributes['vn_lastprogresson'] = $deal.Attributes['vn_stageenteredon']
    $probe.Rows[$deal.Id] = $deal

    $probe.TransitionStages = [Microsoft.Xrm.Sdk.EntityCollection]::new()
    foreach ($name in @('Qualify', 'Develop', 'Propose', 'Close')) {
        $stage = New-QualificationRow $probe 'processstage' ([Guid]::NewGuid()) @{
            stagename = $name; processid = $probe.Process.ToEntityReference()
        }
        $probe.TransitionStages.Entities.Add($stage)
    }
    $probe.TransitionBpfId = $fixture.BpfId
    $bpf = New-QualificationRow $probe 'vn_opportunitysalesprocess' $probe.TransitionBpfId @{
        bpf_vn_opportunityid = $deal.ToEntityReference()
        activestageid = $probe.TransitionStages.Entities[0].ToEntityReference()
        traversedpath = $probe.TransitionStages.Entities[0].Id.ToString('D')
        processid = $probe.Process.ToEntityReference()
        statecode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
        statuscode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    }
    $bpf.RowVersion = '10'
    $fixture['Bpf'] = $bpf
    return $fixture
}

function Add-TransitionLine($fixture) {
    $deal = $fixture.Opportunity
    $probe = $fixture.Probe
    $probe.TransitionLineId = [Guid]::NewGuid()
    New-QualificationRow $probe 'vn_opportunityline' $probe.TransitionLineId @{
        vn_netamount = [Microsoft.Xrm.Sdk.Money]::new(125)
        vn_discountpercent = [decimal]0
        ownerid = $deal.Attributes['ownerid']
        owningbusinessunit = $deal.Attributes['owningbusinessunit']
        transactioncurrencyid = $deal.Attributes['transactioncurrencyid']
    } | Out-Null
    $deal.Attributes['vn_total'] = [Microsoft.Xrm.Sdk.Money]::new(125)
}

function Invoke-Transition($fixture) {
    $runTransitionMethod.Invoke($fixture.Probe.PSObject.BaseObject, @($transitionHandler.PSObject.BaseObject))
}

function New-TransitionLatch($fixture) {
    $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $fixture.Opportunity.Id)
    $target.Attributes['vn_commandsequence'] = [int]1
    $target.Attributes['vn_opportunityid'] = $target.Id
    $target.Attributes['modifiedon'] = [DateTime]::UtcNow
    $target.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.Root.UserId)
    $context = New-NestedWriteContext $fixture.Root 'Update' $target $fixture.Root.UserId
    $context.PreEntityImages['PreImage'] = $fixture.Opportunity
    return $context
}

Test-Case 'EXT11 accepts the observed markerless conditional Update and rejects sequence or field substitution' {
    $fixture = New-TransitionFixture
    $child = New-TransitionLatch $fixture
    Assert-True ($child.ParentContext.ParentContext.SharedVariables.Count -eq 0)
    Invoke-NativeQualificationGuard $fixture $child
    Assert-True (($fixture.Probe.TraceLines -match 'accepted EXT11 conditional parent sequence').Count -eq 1)
    $child.InputParameters['Target'].Attributes['vn_commandsequence'] = [int]2
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $child.InputParameters['Target'].Attributes['vn_commandsequence'] = [int]1
    $child.InputParameters['Target'].Attributes['vn_need'] = 'unexpected business field'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $child.InputParameters['Target'].Attributes.Remove('vn_need') | Out-Null
    $child.ParentContext.InputParameters['ConcurrencyBehavior'] = [Microsoft.Xrm.Sdk.ConcurrencyBehavior]::AlwaysOverwrite
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 requires the signed exclusive handler, the bound record and the caller rights' {
    $fixture = New-TransitionFixture
    $child = New-TransitionLatch $fixture
    $fixture.Probe.HasCompetingQualificationStep = $true
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $fixture.Probe.HasCompetingQualificationStep = $false
    $fixture.Handler.Attributes['typename'] = 'Other.Plugin'
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $fixture.Handler.Attributes['typename'] = 'vn_crm.s.CustomApi.TransitionOpportunity'
    $fixture.Probe.InaccessibleRecord = $fixture.Opportunity.Id
    Assert-CrmError 'not authorized' { Invoke-NativeQualificationGuard $fixture $child }
    $fixture.Probe.InaccessibleRecord = [Guid]::Empty
    $wrong = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    $fixture.Root.InputParameters['Target'] = $wrong
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 rejects direct writes and caller-supplied scope or tag values' {
    $fixture = New-TransitionFixture
    $child = New-TransitionLatch $fixture
    $child.PreEntityImages['PreImage'] = $fixture.Opportunity
    $child.ParentContext = $null
    $child.SharedVariables['tag'] = 'vn_TransitionOpportunity'
    $child.SharedVariables['VN.Internal.OpportunitySequenceUpdate'] = [int]1
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 moves all three adjacent stages and mirrors the BPF under the verified Writer' {
    $fixture = New-TransitionFixture
    Add-TransitionLine $fixture
    $api = $fixture.Root
    $probe = $fixture.Probe
    $id = $fixture.Opportunity.Id
    $fixture.Bpf.Attributes['timezoneruleversionnumber'] = [int]7
    $fixture.Bpf.Attributes['utcconversiontimezonecode'] = [int]8
    foreach ($sequence in 1..3) {
        if ($sequence -gt 1) { $api.InputParameters['TargetStage'] = [int](100000000 + $sequence) }
        Invoke-Transition $fixture
        $saved = $probe.Rows[$id]
        $bpf = $probe.Rows[$probe.TransitionBpfId]
        Assert-True ($api.OutputParameters['CommandSequence'] -eq $sequence)
        Assert-True ($saved.Attributes['vn_stage'].Value -eq (100000000 + $sequence))
        Assert-True ($saved.Attributes['vn_probability'] -eq @(10, 30, 60, 90)[$sequence])
        Assert-True ($saved.Attributes['vn_lastprogresson'] -eq $saved.Attributes['vn_stageenteredon'])
        Assert-True ($bpf.Attributes['activestageid'].Id -eq $probe.TransitionStages.Entities[$sequence].Id)
        Assert-True ($bpf.Attributes['traversedpath'].Split(',').Length -eq ($sequence + 1))
        Assert-True ($bpf.Attributes['activestagestartedon'] -eq $saved.Attributes['vn_stageenteredon'])
        Assert-True ($bpf.Attributes['timezoneruleversionnumber'] -eq 7)
        Assert-True ($bpf.Attributes['utcconversiontimezonecode'] -eq 8)
        $api.InputParameters['ExpectedRowVersion'] = $saved.RowVersion
        $api.SharedVariables.Clear()
    }
    Assert-True (($probe.TransitionWrites -join ',') -eq 'Latch,Commercial,BPF,Latch,Commercial,BPF,Latch,Commercial,BPF')
    Assert-True (($probe.TraceLines -match 'accepted EXT11 BPF Update').Count -eq 3)
}

Test-Case 'EXT11 accepts explicit and absent or null TargetStage consistently' {
    foreach ($shape in @('Explicit', 'Omitted', 'Null')) {
        $fixture = New-TransitionFixture
        if ($shape -eq 'Explicit') { $fixture.Root.InputParameters['TargetStage'] = [int]100000001 }
        if ($shape -eq 'Null') { $fixture.Root.InputParameters['TargetStage'] = $null }
        Invoke-Transition $fixture
        Assert-True ($fixture.Root.OutputParameters['Stage'] -eq 100000001)
        Assert-True (($fixture.Probe.TraceLines -match 'Current=100000000; Requested=.*; Expected=100000001').Count -ge 2)
    }
}

Test-Case 'EXT11 rejects projected invalid integers, backward or skipped stages, and a wrong SDK type' {
    foreach ($requested in @([int]0, [int]-1, [int]100000000, [int]100000002, [int]100000004, '100000001')) {
        $fixture = New-TransitionFixture
        $fixture.Root.InputParameters['TargetStage'] = $requested
        Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_commandsequence'] -eq 0)
        if ($requested -is [int]) {
            Assert-True (($fixture.Probe.TraceLines -match "SdkType=System.Int32; Value=$requested;").Count -eq 1)
            Assert-True (($fixture.Probe.TraceLines -match "Current=100000000; Requested=$requested; Expected=100000001").Count -eq 1)
        } else {
            Assert-True (($fixture.Probe.TraceLines -match 'SdkType=System.String; Value=\(none\)').Count -eq 1)
        }
    }

    $fixture = New-TransitionFixture
    $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
    Assert-CrmError 'No further stage advancement' { Invoke-Transition $fixture }
    Assert-True (($fixture.Probe.TraceLines -match 'Current=100000003; Requested=\(omitted\); Expected=\(none\)').Count -eq 1)
}

Test-Case 'EXT11 enforces persisted readiness for Develop, Propose and Close' {
    $fixture = New-TransitionFixture
    $fixture.Opportunity.Attributes.Remove('vn_decisionmaker') | Out-Null
    Assert-CrmError 'CRM007.*Decision-Maker' { Invoke-Transition $fixture }

    $fixture = New-TransitionFixture
    $fixture.Contact.Attributes['parentcustomerid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('account', [Guid]::NewGuid())
    Assert-CrmError 'CRM004' { Invoke-Transition $fixture }

    $fixture = New-TransitionFixture
    $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    Assert-CrmError 'CRM007.*positive Line' { Invoke-Transition $fixture }

    $fixture = New-TransitionFixture
    Add-TransitionLine $fixture
    $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000002)
    $fixture.Opportunity.Attributes.Remove('vn_expectedclosedate') | Out-Null
    Assert-CrmError 'CRM007.*Expected Close Date' { Invoke-Transition $fixture }
}

function New-OrdinaryOpportunityUpdate($fixture) {
    $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $fixture.Opportunity.Id)
    $target.Attributes['vn_opportunityid'] = $target.Id
    $target.Attributes['vn_nextstep'] = 'Review next step'
    $child = New-NestedWriteContext $fixture.Root 'Update' $target $fixture.Root.UserId
    $child.ParentContext = $null
    $child.PrimaryEntityId = $target.Id
    $child.PreEntityImages['PreImage'] = $fixture.Opportunity
    return $child
}

Test-Case 'Ordinary Opportunity saves accept a verified identity echo and preserve progress rules' {
    $fixture = New-TransitionFixture
    $context = New-OrdinaryOpportunityUpdate $fixture
    $target = $context.InputParameters['Target']
    Invoke-NativeQualificationGuard $fixture $context
    Assert-True (-not $target.Contains('vn_opportunityid'))
    Assert-True ($target.Attributes['vn_nextstep'] -eq 'Review next step' -and $target.Contains('vn_lastprogresson'))

    $context = New-OrdinaryOpportunityUpdate $fixture
    $target = $context.InputParameters['Target']
    $target.Attributes.Remove('vn_nextstep') | Out-Null
    $target.Attributes['vn_name'] = 'Ordinary rename'
    Invoke-NativeQualificationGuard $fixture $context
    Assert-True (-not $target.Contains('vn_lastprogresson'))
}

function New-OrdinaryDateUpdate($fixture, $version, $field = 'vn_nextfollowupdate') {
    $context = New-OrdinaryOpportunityUpdate $fixture
    $target = $context.InputParameters['Target']
    $target.Attributes.Remove('vn_nextstep') | Out-Null
    $target.Attributes[$field] = [datetime]::UtcNow.Date.AddDays(10)
    $target.Attributes['timezoneruleversionnumber'] = $version
    return $context
}

Test-Case 'Ordinary Develop date saves strip native metadata and preserve BR29 progress' {
    foreach ($field in 'vn_nextfollowupdate', 'vn_expectedclosedate', 'vn_buyingtargetdate') {
        $fixture = New-TransitionFixture
        $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
        $fixture.Opportunity.Attributes[$field] = [datetime]::UtcNow.Date.AddDays(4)
        $context = New-OrdinaryDateUpdate $fixture 0 $field
        $target = $context.InputParameters['Target']
        $date = $target.Attributes[$field]
        Invoke-NativeQualificationGuard $fixture $context
        Assert-True (!$target.Contains('timezoneruleversionnumber') -and $target.Attributes[$field] -eq $date)
        Assert-True ($target.Contains('vn_lastprogresson') -eq ($field -ne 'vn_buyingtargetdate'))
    }
}

Test-Case 'Unchanged follow-up with native metadata does not refresh progress' {
    $fixture = New-TransitionFixture
    foreach ($version in -1, [int]::MaxValue) {
        $context = New-OrdinaryDateUpdate $fixture $version
        $target = $context.InputParameters['Target']
        $fixture.Opportunity.Attributes['vn_nextfollowupdate'] = $target.Attributes['vn_nextfollowupdate']
        Invoke-NativeQualificationGuard $fixture $context
        Assert-True (!$target.Contains('timezoneruleversionnumber') -and !$target.Contains('vn_lastprogresson'))
    }
}

Test-Case 'Ordinary dates reject invalid timezone versions' {
    $fixture = New-TransitionFixture
    foreach ($version in $null, '0', 0L, $false, -2, [int]::MinValue, 2147483648L) {
        $context = New-OrdinaryDateUpdate $fixture $version
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    }
}

Test-Case 'Timezone echo requires an ordinary typed date' {
    $fixture = New-TransitionFixture
    foreach ($field in 'vn_name', 'vn_nextfollowupdate', 'vn_expectedclosedate') {
        $context = New-OrdinaryDateUpdate $fixture 0
        $target = $context.InputParameters['Target']
        $target.Attributes.Remove('vn_nextfollowupdate') | Out-Null
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
        $target.Attributes[$field] = if ($field -eq 'vn_nextfollowupdate') { $null } else { 'text' }
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    }
}

Test-Case 'Date echoes cannot authorize protected fields or reassignment' {
    $fixture = New-TransitionFixture
    foreach ($field in 'vn_stage','statecode','statuscode','ownerid','owningbusinessunit','vn_probability','vn_total','vn_lastprogresson','vn_commandsequence') {
        $context = New-OrdinaryDateUpdate $fixture 0
        $context.InputParameters['Target'].Attributes[$field] = $fixture.Opportunity.Attributes[$field]
        $code = if ($field -in 'ownerid','owningbusinessunit') { 'CRM018' } else { 'CRM006' }
        Assert-CrmError $code { Invoke-NativeQualificationGuard $fixture $context }
    }
}

Test-Case 'Closed Opportunity rejects ordinary date with native metadata' {
    $fixture = New-TransitionFixture
    $fixture.Opportunity.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $context = New-OrdinaryDateUpdate $fixture 0
    Assert-CrmError 'CRM006.*Closed Opportunities' { Invoke-NativeQualificationGuard $fixture $context }
}

Test-Case 'Ordinary Opportunity saves reject forged, malformed and unexpected identities and protected fields' {
    $fixture = New-TransitionFixture
    $context = New-OrdinaryOpportunityUpdate $fixture
    $target = $context.InputParameters['Target']
    foreach ($echo in @([Guid]::NewGuid(), [Guid]::Empty, $target.Id.ToString('D'), $null)) {
        $target.Attributes['vn_opportunityid'] = $echo
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    }

    $target.Attributes['vn_opportunityid'] = $target.Id
    $context.PrimaryEntityId = [Guid]::NewGuid()
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $context.PrimaryEntityId = $target.Id
    $fixture.Opportunity.Attributes['vn_opportunityid'] = [Guid]::NewGuid()
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $fixture.Opportunity.Attributes['vn_opportunityid'] = $target.Id
    $context.PreEntityImages['PreImage'] = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', [Guid]::NewGuid())
    $context.PreEntityImages['PreImage'].Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
    $context.PreEntityImages['PreImage'].Attributes['statuscode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000000)
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $context.PreEntityImages['PreImage'] = $fixture.Opportunity

    $target.Attributes['vn_leadid'] = $target.Id
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $target.Attributes.Remove('vn_leadid') | Out-Null
    $target.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $context }
    $target.Attributes.Remove('vn_stage') | Out-Null
    $fixture.Opportunity.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    Assert-CrmError 'Closed Opportunities' { Invoke-NativeQualificationGuard $fixture $context }
}

Test-Case 'EXT11 stage authorization rejects skipping, substituted values and missing parent coordination' {
    $fixture = New-TransitionFixture
    $deal = $fixture.Opportunity
    $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $deal.Id)
    $target.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    $target.Attributes['vn_probability'] = [int]30
    $child = New-NestedWriteContext $fixture.Root 'Update' $target $fixture.Root.UserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $deal.RowVersion = '43'
    $deal.Attributes['vn_commandsequence'] = [int]1
    $deal.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $fixture.Root.UserId)
    $target.Attributes['vn_probability'] = [int]60
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $target.Attributes['vn_probability'] = [int]30
    $fixture.Root.InputParameters['TargetStage'] = [int]100000002
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $fixture.Root.InputParameters.Remove('TargetStage') | Out-Null
    $target.Attributes['vn_lastprogresson'] = [DateTime]::UtcNow
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 verifies the BPF writer, instance and path against the complete broker Update payload' {
    $fixture = New-TransitionFixture
    $probe = $fixture.Probe
    $api = $fixture.Root
    $deal = $fixture.Opportunity
    $deal.RowVersion = '44'
    $deal.Attributes['vn_commandsequence'] = [int]1
    $deal.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    $deal.Attributes['vn_probability'] = [int]30
    $salesCaller = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $api.UserId)
    $deal.Attributes['modifiedby'] = $salesCaller
    $stage = $probe.TransitionStages.Entities[1].ToEntityReference()
    $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunitysalesprocess', $probe.TransitionBpfId)
    $target.Attributes['activestageid'] = $stage
    $path = $fixture.Bpf.Attributes['traversedpath'] + ',' + $stage.Id.ToString('D')
    $target.Attributes['traversedpath'] = $path
    $writer = $probe.Configuration['vn_InternalWriterId']
    $target.Attributes['businessprocessflowinstanceid'] = $target.Id
    $target.Attributes['activestagestartedon'] = [DateTime]::UtcNow.AddMinutes(-5)
    $target.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $writer)
    $target.Attributes['modifiedon'] = [DateTime]::UtcNow
    $target.Attributes['modifiedonbehalfby'] = $salesCaller
    $target.Attributes['timezoneruleversionnumber'] = [int]0
    $target.Attributes['utcconversiontimezonecode'] = [int]-1

    $wrongWriter = New-NestedWriteContext $api 'Update' $target $api.UserId
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $wrongWriter }

    $api.InitiatingUserId = $writer
    $child = New-NestedWriteContext $api 'Update' $target $writer
    $child.PreEntityImages['PreImage'] = Copy-ScopeTarget $fixture.Bpf
    $nativeParent = $child.ParentContext
    $child.ParentContext = $null
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $child.ParentContext = $nativeParent

    $badEchoes = @(
        @{ Field = 'businessprocessflowinstanceid'; Value = [Guid]::NewGuid() },
        @{ Field = 'businessprocessflowinstanceid'; Value = $target.Id.ToString('D') },
        @{ Field = 'activestagestartedon'; Value = 'bad timestamp' },
        @{ Field = 'activestagestartedon'; Value = [DateTime]::MinValue },
        @{ Field = 'modifiedon'; Value = 'bad audit date' },
        @{ Field = 'modifiedby'; Value = [Microsoft.Xrm.Sdk.EntityReference]::new('account', $writer) },
        @{ Field = 'modifiedonbehalfby'; Value = 'bad delegate' },
        @{ Field = 'timezoneruleversionnumber'; Value = '0' },
        @{ Field = 'utcconversiontimezonecode'; Value = [int]-2 },
        @{ Field = 'statecode'; Value = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0) }
    )
    foreach ($bad in $badEchoes) {
        $hadField = $target.Contains($bad.Field)
        if ($hadField) { $previousValue = $target.Attributes[$bad.Field] }
        $target.Attributes[$bad.Field] = $bad.Value
        Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
        if ($hadField) { $target.Attributes[$bad.Field] = $previousValue }
        else { $target.Attributes.Remove($bad.Field) | Out-Null }
    }

    Invoke-NativeQualificationGuard $fixture $child
    Assert-True ($target.Attributes['activestagestartedon'] -eq $deal.Attributes['vn_stageenteredon'])
    Assert-True (-not $target.Contains('timezoneruleversionnumber') -and -not $target.Contains('utcconversiontimezonecode'))
    $target.Attributes['traversedpath'] = $stage.Id.ToString('D')
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $target.Attributes['traversedpath'] = $path
    $child.PreEntityImages['PreImage'].Attributes['bpf_vn_opportunityid'] =
        [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $child.PreEntityImages['PreImage'].Attributes['bpf_vn_opportunityid'] = $deal.ToEntityReference()
    $deal.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
    $before = $probe.ExplicitSalesServiceRequests
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    Assert-True ($probe.ExplicitSalesServiceRequests -eq $before)
}

Test-Case 'EXT11 rejects a stale token before a write and rolls back a simulated BPF fault' {
    $fixture = New-TransitionFixture
    $api = $fixture.Root
    $api.InputParameters['ExpectedRowVersion'] = '41'
    Assert-CrmError 'CRM021' { Invoke-Transition $fixture }
    Assert-True ($fixture.Probe.TransitionWrites.Count -eq 0)
    $api.InputParameters['ExpectedRowVersion'] = '42'
    $fixture.Probe.FailBpfUpdate = $true
    Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
    $saved = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    Assert-True (($fixture.Probe.TransitionWrites -join ',') -eq 'Latch,Commercial')
    Assert-True ($saved.RowVersion -eq '42' -and $saved.Attributes['vn_commandsequence'] -eq 0)
    Assert-True ($saved.Attributes['vn_stage'].Value -eq 100000000)
    Assert-True (-not $api.OutputParameters.Contains('Stage'))
}

if ($DevEmptyGuidCompatibility) {
    Test-Case 'DEV EXT11 logs sanitized nested privilege details when the BPF Update fails before PL02' {
        $fixture = New-TransitionFixture
        $probe = $fixture.Probe
        $caller = $fixture.Root.InitiatingUserId
        $writerId = $probe.Configuration['vn_InternalWriterId']
        $outer = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
        $outer.ErrorCode = -2147220970
        $outer.ActivityId = [Guid]::NewGuid()
        $outer.Message = 'Private outer fault data'
        $inner = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
        $inner.ErrorCode = -2147220960
        $inner.ActivityId = [Guid]::NewGuid()
        $inner.Message = 'Private customer data and raw exception'
        $inner.ErrorDetails['PrivilegeName'] = 'prvWritevn_opportunitysalesprocess'
        $inner.ErrorDetails['PrincipalId'] = $caller
        $inner.ErrorDetails['EntityLogicalName'] = 'vn_opportunitysalesprocess'
        $inner.ErrorDetails['ObjectTypeCode'] = [int]12345
        $inner.ErrorDetails['CustomerDisplayName'] = 'Sensitive customer name'
        $outer.InnerFault = $inner
        $probe.TransitionBpfSdkFault = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($outer)

        Assert-CrmError "CRM006.*could not be completed" { Invoke-Transition $fixture }

        $traces = $probe.TraceLines -join [Environment]::NewLine
        Assert-True ($traces.Contains('IntendedIdentity=configured Internal Writer; IntendedWriterIsInitiator=False; IntendedWriterIsApiUser=False'))
        Assert-True ($traces.Contains("Code=-2147220970 (0x80040216); SDK activity=$($outer.ActivityId); inner level=0"))
        Assert-True ($traces.Contains("Code=-2147220960 (0x80040220); SDK activity=$($inner.ActivityId); inner level=1"))
        Assert-True ($traces.Contains('missing privilege=prvWritevn_opportunitysalesprocess; checked principal=initiating caller; affected table=vn_opportunitysalesprocess; OTC=12345'))
        Assert-True ($traces.Contains($fixture.Root.CorrelationId.ToString()))
        Assert-True (-not $traces.Contains('accepted EXT11 BPF Update'))
        foreach ($sensitive in @($caller.ToString(), $writerId.ToString(), $fixture.Opportunity.Id.ToString(),
            $outer.Message, $inner.Message, 'Sensitive customer name')) {
            Assert-True (-not $traces.Contains($sensitive))
        }

        $saved = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True (($probe.TransitionWrites -join ',') -eq 'Latch,Commercial')
        Assert-True ($saved.RowVersion -eq '42' -and $saved.Attributes['vn_commandsequence'] -eq 0)
        Assert-True ($saved.Attributes['vn_stage'].Value -eq 100000000)
        Assert-True ($probe.Rows[$probe.TransitionBpfId].RowVersion -eq '10')
        Assert-True ($fixture.Root.OutputParameters.Count -eq 0)
    }

    Test-Case 'DEV EXT11 retains the original BPF SDK fault even if diagnostic tracing fails' {
        foreach ($failDiagnostic in @($false, $true)) {
            $fixture = New-TransitionFixture
            $probe = $fixture.Probe
            $probe.FailTransitionBpfDiagnostic = $failDiagnostic
            $fault = [Microsoft.Xrm.Sdk.OrganizationServiceFault]::new()
            $fault.ErrorCode = -2147220960
            $probe.TransitionBpfSdkFault = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($fault)
            $writerId = $probe.Configuration['vn_InternalWriterId']
            $parentId = $fixture.Opportunity.Id
            $fixture.Root.SharedVariables['VN.Internal.LatchedOpportunity'] = $parentId
            $target = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunitysalesprocess', $probe.TransitionBpfId)
            $target.Attributes['activestageid'] = $probe.TransitionStages.Entities[1].ToEntityReference()
            $target.Attributes['traversedpath'] = $fixture.Bpf.Attributes['traversedpath'] + ',' + $target.Attributes['activestageid'].Id.ToString('D')
            $contextType = $assembly.GetType('vn_crm.s.Infrastructure.PluginContext', $true)
            $plugin = [Activator]::CreateInstance($contextType, @($probe.PSObject.BaseObject))
            $write = Get-Method 'Security.ProtectedOperationScope' 'WriteOpportunityChange'

            $caught = $false
            try {
                $write.Invoke($null, @($plugin, $parentId, $target, $writerId, 'Update'))
            } catch {
                $caught = $true
                Assert-True ([object]::ReferenceEquals($_.Exception.InnerException, $probe.TransitionBpfSdkFault))
            }

            Assert-True $caught
            Assert-True ($fixture.Root.OutputParameters.Count -eq 0)
        }
    }
}

Test-Case 'EXT11 Lost completes the native direct-parent lifecycle callback and preserves commercial totals' {
    $fixture = New-TransitionFixture 'Lost'
    Add-TransitionLine $fixture
    Invoke-Transition $fixture
    $saved = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($saved.Attributes['statecode'].Value -eq 1 -and $saved.Attributes['statuscode'].Value -eq 100000002)
    Assert-True ($saved.Attributes['vn_probability'] -eq 0 -and $saved.Attributes['vn_closedamount'].Value -eq 0)
    Assert-True ($saved.Attributes['vn_total'].Value -eq 125)
    Assert-True (($fixture.Probe.TraceLines -match 'accepted EXT11 Lost lifecycle SetStateDynamicEntity').Count -eq 1)
}

Test-Case 'EXT11 Won uses saved totals and rejects a required approval without a valid current Request' {
    foreach ($threshold in @('100', '5000')) {
        $fixture = New-TransitionFixture 'Won'
        Add-TransitionLine $fixture
        $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
        $fixture.Probe.TransitionApprovalAmount = $threshold
        if ($threshold -eq '100') {
            Assert-CrmError 'CRM012' { Invoke-Transition $fixture }
            Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_commandsequence'] -eq 0)
        } else {
            Invoke-Transition $fixture
            $saved = $fixture.Probe.Rows[$fixture.Opportunity.Id]
            Assert-True ($saved.Attributes['statecode'].Value -eq 1 -and $saved.Attributes['statuscode'].Value -eq 100000001)
            Assert-True ($saved.Attributes['vn_probability'] -eq 100 -and $saved.Attributes['vn_closedamount'].Value -eq 125)
        }
    }
}


foreach ($command in @('Won', 'Lost')) {
    Test-Case "EXT11 $command accepts the native closing-field Update and completes the scoped lifecycle" {
        $fixture = New-TransitionFixture $command
        Add-TransitionLine $fixture
        $deal = $fixture.Opportunity
        $startingStage = if ($command -eq 'Won') { 100000003 } else { 100000001 }
        $deal.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new($startingStage)
        $deal.Attributes['vn_probability'] = [int]$(if ($command -eq 'Won') { 90 } else { 30 })
        $deal.Attributes['timezoneruleversionnumber'] = [int]7
        $entered = $deal.Attributes['vn_stageenteredon']
        $bpf = $fixture.Bpf
        $stageIndex = $startingStage - 100000000
        $stages = $fixture.Probe.TransitionStages.Entities
        $bpf.Attributes['activestageid'] = $stages[$stageIndex].ToEntityReference()
        $traversed = (0..$stageIndex | ForEach-Object { $stages[$_].Id.ToString('D') }) -join ','
        $bpf.Attributes['traversedpath'] = $traversed
        $fixture.Probe.TransitionCommercialEchoes['timezoneruleversionnumber'] = [int]0

        Invoke-Transition $fixture

        $trace = $fixture.Probe.TraceLines -join ' '
        $fields = 'modifiedby:EntityReference, modifiedon:DateTime, modifiedonbehalfby:null, timezoneruleversionnumber:Int32, ' +
            'vn_actualclosedate:DateTime, vn_closecomments:String, vn_closedamount:Money, '
        if ($command -eq 'Lost') { $fields += 'vn_lossreason:OptionSetValue, ' }
        $fields += 'vn_opportunityid:Guid, vn_probability:Int32'
        Assert-True ($trace.Contains("Target=$fields. CorrelationId:"))
        Assert-True ($trace.Contains("accepted EXT11 $command lifecycle SetStateDynamicEntity"))
        Assert-True (($fixture.Probe.TransitionWrites -join ',') -eq 'Latch,Commercial,Outcome')

        $saved = $fixture.Probe.Rows[$deal.Id]
        $expectedStatus = if ($command -eq 'Won') { 100000001 } else { 100000002 }
        $expectedProbability = if ($command -eq 'Won') { 100 } else { 0 }
        $expectedAmount = if ($command -eq 'Won') { 125 } else { 0 }
        Assert-True ($saved.Attributes['vn_stage'].Value -eq $startingStage -and $saved.Attributes['vn_stageenteredon'] -eq $entered)
        Assert-True ($saved.Attributes['statecode'].Value -eq 1 -and $saved.Attributes['statuscode'].Value -eq $expectedStatus)
        Assert-True ($saved.Attributes['vn_probability'] -eq $expectedProbability -and $saved.Attributes['vn_closedamount'].Value -eq $expectedAmount)
        Assert-True ($saved.Attributes['vn_commandsequence'] -eq 1 -and $fixture.Root.OutputParameters['CommandSequence'] -eq 1)
        Assert-True ($saved.Attributes['vn_actualclosedate'] -eq $fixture.Root.InputParameters['ActualCloseDate'])
        Assert-True ($saved.Attributes['vn_closecomments'] -eq 'Fixture close comments')
        Assert-True ($saved.Attributes['vn_total'].Value -eq 125 -and $saved.Attributes['vn_maxdiscount'] -eq 0)
        Assert-True ($saved.Attributes['timezoneruleversionnumber'] -eq 7)
        if ($command -eq 'Lost') { Assert-True ($saved.Attributes['vn_lossreason'].Value -eq $fixture.Root.InputParameters['LossReason']) }
        $savedBpf = $fixture.Probe.Rows[$bpf.Id]
        Assert-True ($savedBpf.RowVersion -eq '10' -and $savedBpf.Attributes['traversedpath'] -eq $traversed)
        Assert-True ($savedBpf.Attributes['activestageid'].Id -eq $stages[$stageIndex].Id)
        Assert-True ($savedBpf.Attributes['statecode'].Value -eq 0 -and $savedBpf.Attributes['statuscode'].Value -eq 1)

        $fixture.Root.InputParameters['ExpectedRowVersion'] = $saved.RowVersion
        Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
        Assert-True ($fixture.Probe.Rows[$deal.Id].Attributes['vn_commandsequence'] -eq 1)
    }
}

foreach ($echo in @(
    @{ Case = 'a null timezone'; Value = $null }
    @{ Case = 'a non-Int32 timezone'; Value = [long]0 }
    @{ Case = 'an out-of-range timezone'; Value = [int]-2 }
    @{ Case = 'an extra protected field alongside a valid timezone'; Value = [int]0 }
)) {
    Test-Case "EXT11 closing Update rejects $($echo.Case) and rolls back the latch" {
        $fixture = New-TransitionFixture 'Lost'
        $fixture.Probe.TransitionCommercialEchoes['timezoneruleversionnumber'] = $echo.Value
        if ($echo.Case -like 'an extra*') {
            $fixture.Probe.TransitionCommercialEchoes['vn_total'] = [Microsoft.Xrm.Sdk.Money]::new(999)
        }
        Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
        Assert-True (($fixture.Probe.TransitionWrites -join ',') -eq 'Latch')
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
        Assert-True (!$fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes.Contains('vn_actualclosedate'))
    }
}

Test-Case 'EXT11 rolls back verified commercial fields if the later lifecycle callback is rejected' {
    $fixture = New-TransitionFixture 'Lost'
    $fixture.Probe.TransitionCommercialEchoes['timezoneruleversionnumber'] = [int]0
    $fixture.Probe.RejectTransitionCallbackStatus = $true
    Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
    Assert-True (($fixture.Probe.TransitionWrites -join ',') -eq 'Latch,Commercial')
    $saved = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($saved.RowVersion -eq '42' -and $saved.Attributes['vn_commandsequence'] -eq 0)
    Assert-True ($saved.Attributes['statecode'].Value -eq 0 -and $saved.Attributes['vn_probability'] -eq 10)
    Assert-True (!$saved.Attributes.Contains('vn_actualclosedate') -and !$saved.Attributes.Contains('vn_closecomments'))
    Assert-True ($fixture.Probe.Rows[$fixture.Bpf.Id].RowVersion -eq '10')
}

Test-Case 'EXT11 does not normalize the closing timezone on a latch or a direct closing-field Update' {
    $fixture = New-TransitionFixture 'Lost'
    $child = New-TransitionLatch $fixture
    $target = $child.InputParameters['Target']
    $target.Attributes['timezoneruleversionnumber'] = [int]0
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }

    $target.Attributes.Remove('vn_commandsequence') | Out-Null
    $target.Attributes['vn_actualclosedate'] = [DateTime]::UtcNow.Date
    $target.Attributes['vn_closecomments'] = 'Direct patch'
    $child.ParentContext = $null
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

foreach ($invalid in @(
    @{ Command = 'Won'; Parameter = 'Comments'; Value = ' ' }
    @{ Command = 'Won'; Parameter = 'ActualCloseDate'; Value = [DateTime]::UtcNow.Date.AddDays(1) }
    @{ Command = 'Lost'; Parameter = 'LossReason'; Value = $null }
    @{ Command = 'Lost'; Parameter = 'LossReason'; Value = [int]0 }
)) {
    Test-Case "EXT11 $($invalid.Command) rejects invalid $($invalid.Parameter) ($($invalid.Value))" {
        $fixture = New-TransitionFixture $invalid.Command
        if ($invalid.Command -eq 'Won') {
            Add-TransitionLine $fixture
            $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000003)
        }
        $fixture.Root.InputParameters[$invalid.Parameter] = $invalid.Value
        Assert-CrmError 'CRM014' { Invoke-Transition $fixture }
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
    }
}


Test-Case 'EXT11 direct lifecycle calls and an unrelated outcome under a valid ancestor are rejected' {
    $fixture = New-TransitionFixture 'Lost'
    $api = $fixture.Root
    $child = New-TransitionLatch $fixture
    $child.MessageName = 'SetStateDynamicEntity'
    $child.InputParameters.Clear()
    $child.InputParameters['EntityMoniker'] = $fixture.Opportunity.ToEntityReference()
    $child.InputParameters['State'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1)
    $child.InputParameters['Status'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    $child.ParentContext = $null
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
    $child.ParentContext = $api
    $deal = $fixture.Opportunity
    $deal.RowVersion = '44'
    $deal.Attributes['vn_commandsequence'] = [int]1
    $deal.Attributes['modifiedby'] = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', $api.UserId)
    Assert-CrmError 'CRM006' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 rejects a technical identity even if it can call the registered API' {
    $fixture = New-TransitionFixture
    $fixture.Probe.Configuration['vn_AutomationWorkerId'] = $fixture.Root.UserId
    $child = New-TransitionLatch $fixture
    Assert-CrmError 'authorized sales user' { Invoke-NativeQualificationGuard $fixture $child }
}

Test-Case 'EXT11 final readback rejects a closure that loses its progress timestamp' {
    $fixture = New-TransitionFixture 'Lost'
    $fixture.Probe.DropTransitionField = 'vn_lastprogresson'
    Assert-CrmError 'saved Opportunity transition could not be verified' { Invoke-Transition $fixture }
    Assert-True (($fixture.Probe.TransitionWrites -join ',') -eq 'Latch,Commercial,Outcome')
    Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['statecode'].Value -eq 0)
}

Test-Case 'EXT11 rolls back when the persisted close fields do not match the authorized payload' {
    $fixture = New-TransitionFixture 'Lost'
    $fixture.Probe.DropTransitionField = 'vn_closecomments'
    Assert-CrmError 'CRM006' { Invoke-Transition $fixture }
    $saved = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($saved.Attributes['vn_commandsequence'] -eq 0 -and $saved.Attributes['statecode'].Value -eq 0)
}


Add-Type -Path (Join-Path $PSScriptRoot 'Test-M3LineProbe.cs') -ReferencedAssemblies ($leadProbeReferences + [System.ServiceModel.FaultException].Assembly.Location)
$lineHandler = $assembly.CreateInstance('vn_crm.s.CustomApi.EditOpportunityLine')

function New-LineFixture {
    $base = New-TransitionFixture
    $probe = [NativeLineProbe]::new()
    foreach ($entry in $base.Probe.Configuration.GetEnumerator()) { $probe.Configuration[$entry.Key] = $entry.Value }
    foreach ($entry in $base.Probe.Rows.GetEnumerator()) { $probe.Rows[$entry.Key] = $entry.Value }
    $probe.Root = $base.Root
    $probe.Guard = $leadGuard
    $opp = $base.Opportunity
    $opp.Attributes['vn_commandsequence'] = [int]1
    $opp.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    $opp.Attributes['vn_probability'] = [int]30
    $opp.Attributes['vn_lastprogresson'] = [DateTime]::UtcNow.AddDays(-1)
    $root = $probe.Root
    $root.MessageName = 'vn_EditOpportunityLine'
    $handler = $base.Handler
    $handler.Attributes['typename'] = 'vn_crm.s.CustomApi.EditOpportunityLine'
    $step = $probe.Rows[$root.OwningExtension.Id]
    $probe.Rows[$step.Attributes['sdkmessageid'].Id].Attributes['name'] = $root.MessageName
    $product = New-QualificationRow $probe 'vn_product' ([Guid]::NewGuid()) @{
        vn_name = 'Fixture Product'; vn_sku = 'P-100'; vn_unitprice = [Microsoft.Xrm.Sdk.Money]::new([decimal]100.0050)
        statecode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
        transactioncurrencyid = $opp.Attributes['transactioncurrencyid']
    }
    $root.InputParameters.Clear()
    $root.InputParameters['Target'] = $opp.ToEntityReference()
    $root.InputParameters['Operation'] = 'Add'
    $root.InputParameters['ExpectedRowVersion'] = '42'
    $root.InputParameters['LineId'] = [Guid]::NewGuid()
    $root.InputParameters['ProductId'] = $product.Id
    $root.InputParameters['Quantity'] = [decimal]3
    $root.InputParameters['DiscountPercent'] = [decimal]10
    return @{ Probe = $probe; Root = $root; Opportunity = $opp; Product = $product }
}

function Invoke-LineCommand($fixture) { $fixture.Probe.Run($lineHandler) }

function Set-LineRemove($fixture) {
    $fixture.Root.InputParameters['Operation'] = 'Remove'
    foreach ($name in @('ProductId','Quantity','DiscountPercent')) { $fixture.Root.InputParameters.Remove($name) | Out-Null }
    $fixture.Root.InputParameters['ExpectedRowVersion'] = $fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion
}

function Set-LineApproval($fixture, [int]$status) {
    $opportunity = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    $request = New-QualificationRow $fixture.Probe 'vn_approvalrequest' ([Guid]::NewGuid()) @{
        vn_opportunity = $opportunity.ToEntityReference(); ownerid = $opportunity.Attributes['ownerid']
        owningbusinessunit = $opportunity.Attributes['owningbusinessunit']; vn_result = [Microsoft.Xrm.Sdk.OptionSetValue]::new($status)
    }
    $opportunity.Attributes['vn_currentapproval'] = $request.ToEntityReference()
    return $request
}

Test-Case 'EXT12 markerless Add and Remove preserve adjacent Opportunity state and exact amounts' {
    $fixture = New-LineFixture
    $probe = $fixture.Probe
    Invoke-LineCommand $fixture
    $line = $probe.Rows[$fixture.Root.InputParameters['LineId']]
    $opportunity = $probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($probe.ProductPrivilegeChecks -eq 4 -and $probe.UnsupportedProductAccess -eq 0)
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Create,Aggregate')
    Assert-True ($line.Attributes['vn_snapshotname'] -eq 'Fixture Product' -and $line.Attributes['vn_snapshotsku'] -eq 'P-100')
    Assert-True ($line.Attributes['vn_unitprice'].Value -eq [decimal]100.0050 -and $line.Attributes['vn_grossamount'].Value -eq [decimal]300.02)
    Assert-True ($line.Attributes['vn_discountamount'].Value -eq [decimal]30 -and $line.Attributes['vn_netamount'].Value -eq [decimal]270.02)
    Assert-True ($opportunity.Attributes['vn_commandsequence'] -eq 2 -and $opportunity.Attributes['vn_stage'].Value -eq 100000001)
    Assert-True ($opportunity.Attributes['vn_total'].Value -eq [decimal]270.02 -and $opportunity.Attributes['vn_maxdiscount'] -eq [decimal]10)
    Assert-True ($opportunity.Attributes['vn_probability'] -eq 30 -and $opportunity.Attributes['vn_lastprogresson'] -gt $fixture.Opportunity.Attributes['vn_lastprogresson'])
    Assert-True ($fixture.Root.OutputParameters['LineId'] -eq $line.Id -and $fixture.Root.OutputParameters['Total'] -eq [decimal]270.02)
    $fixture.Root.InputParameters['ExpectedRowVersion'] = $opportunity.RowVersion
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Writes.Count -eq 0 -and $probe.Rows[$opportunity.Id].RowVersion -eq $opportunity.RowVersion)
    Set-LineRemove $fixture
    Invoke-LineCommand $fixture
    $removed = $probe.Rows[$opportunity.Id]
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Aggregate' -and !$probe.Rows.ContainsKey($line.Id))
    Assert-True ($removed.Attributes['vn_commandsequence'] -eq 3 -and $removed.Attributes['vn_total'].Value -eq 0 -and $removed.Attributes['vn_maxdiscount'] -eq 0)
    Set-LineRemove $fixture
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Writes.Count -eq 0 -and $probe.Rows[$opportunity.Id].RowVersion -eq $removed.RowVersion)
}


Test-Case 'EXT12 accepts the complete live native Line Create payload' {
    $fixture = New-LineFixture
    $fixture.Probe.LiveCreateShape = $true
    Invoke-LineCommand $fixture

    $expectedFields = 'createdby:EntityReference, createdon:DateTime, modifiedby:EntityReference, modifiedon:DateTime, ' +
        'modifiedonbehalfby:null, ownerid:EntityReference, owningbusinessunit:EntityReference, statecode:OptionSetValue, ' +
        'statuscode:OptionSetValue, transactioncurrencyid:EntityReference, vn_discountamount:Money, vn_discountpercent:Decimal, ' +
        'vn_grossamount:Money, vn_name:String, vn_netamount:Money, vn_opportunity:EntityReference, vn_opportunitylineid:Guid, ' +
        'vn_product:EntityReference, vn_quantity:Decimal, vn_snapshotname:String, vn_snapshotsku:String, vn_unitprice:Money'
    $trace = $fixture.Probe.Traces -join ' '
    Assert-True ($trace.Contains("Target=$expectedFields. CorrelationId:"))
    Assert-True (($fixture.Probe.Writes -join ',') -eq 'Latch,Create,Aggregate')

    $line = $fixture.Probe.Rows[$fixture.Root.InputParameters['LineId']]
    Assert-True ($line.Attributes['statecode'].Value -eq 0 -and $line.Attributes['statuscode'].Value -eq 1)
    Assert-True ($line.Attributes['vn_netamount'].Value -eq [decimal]270.02)
}

foreach ($omitted in @('statecode', 'statuscode')) {
    Test-Case "EXT12 accepts a valid Line Create when Dataverse omits $omitted" {
        $fixture = New-LineFixture
        $fixture.Probe.LiveCreateShape = $true
        $fixture.Probe.OmitCreateDefault = $omitted
        Invoke-LineCommand $fixture
        Assert-True (($fixture.Probe.Writes -join ',') -eq 'Latch,Create,Aggregate')
    }
}

foreach ($invalid in @(
    @{ Field = 'statecode'; Case = 'Inactive'; Value = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1) }
    @{ Field = 'statuscode'; Case = 'Inactive status on Active'; Value = [Microsoft.Xrm.Sdk.OptionSetValue]::new(2) }
    @{ Field = 'statecode'; Case = 'null state'; Value = $null }
    @{ Field = 'statuscode'; Case = 'null status'; Value = $null }
    @{ Field = 'statecode'; Case = 'raw integer state'; Value = [int]0 }
    @{ Field = 'statuscode'; Case = 'raw integer status'; Value = [int]1 }
    @{ Field = 'vn_unexpected'; Case = 'unknown field alongside valid defaults'; Value = [int]1 }
)) {
    Test-Case "EXT12 rolls back the live Line Create shape with $($invalid.Case)" {
        $fixture = New-LineFixture
        $probe = $fixture.Probe
        $probe.LiveCreateShape = $true
        $probe.CreateEchoOverrides[$invalid.Field] = $invalid.Value
        Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
        Assert-True (($probe.Writes -join ',') -eq 'Latch')
        Assert-True ($probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
        Assert-True ($probe.Rows[$fixture.Opportunity.Id].Attributes['vn_commandsequence'] -eq 1)
        Assert-True (!$probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    }
}

Test-Case 'EXT12 Active lifecycle values cannot authorize direct Line Create or Line Update' {
    $fixture = New-LineFixture
    $probe = $fixture.Probe
    $probe.LiveCreateShape = $true
    Invoke-LineCommand $fixture
    $line = $probe.Rows[$fixture.Root.InputParameters['LineId']]
    Assert-CrmError 'CRM010' { $probe.CheckDirect('Create', $line) }
    Assert-CrmError 'CRM010' { $probe.CheckDirect('Update', $line) }
}

foreach ($echo in @('statecode', 'statuscode')) {
    Test-Case "EXT12 rejects $echo on the Opportunity aggregate update" {
        $fixture = New-LineFixture
        $fixture.Probe.RejectAt = "Aggregate:$echo"
        Assert-CrmError 'CRM006' { Invoke-LineCommand $fixture }
        Assert-True (($fixture.Probe.Writes -join ',') -eq 'Latch,Create')
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
        Assert-True (!$fixture.Probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    }
}


Test-Case 'EXT12 wrapped Line Delete requires the matching parent pre-image' {
    $fixture = New-LineFixture
    Invoke-LineCommand $fixture
    $probe = $fixture.Probe
    Set-LineRemove $fixture
    $probe.RejectAt = 'Delete:parent-image'
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    $probe.RejectAt = $null
    Invoke-LineCommand $fixture
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Aggregate')
}

foreach ($failure in @('Read', 'AppendTo', 'Depth', 'Inactive', 'Currency')) {
    Test-Case "EXT12 Product authorization and validation reject $failure" {
        $fixture = New-LineFixture
        $probe = $fixture.Probe
        switch ($failure) {
            Read { $probe.ProductRead = $false }
            AppendTo { $probe.ProductAppendTo = $false }
            Depth { $probe.ProductDepth = [Microsoft.Crm.Sdk.Messages.PrivilegeDepth]::Basic }
            Inactive { $fixture.Product.Attributes['statecode'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(1) }
            Currency { $fixture.Product.Attributes['transactioncurrencyid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('transactioncurrency', [Guid]::NewGuid()) }
        }
        $expected = if ($failure -in @('Read','AppendTo','Depth')) { 'organization-level' } else { 'CRM008' }
        Assert-CrmError $expected { Invoke-LineCommand $fixture }
        Assert-True ($probe.Writes.Count -eq 0 -and $probe.UnsupportedProductAccess -eq 0)
    }
}

foreach ($failure in @('Latch:root', 'Latch:root-parent', 'Latch:caller', 'Latch:correlation', 'Latch:transaction',
                       'Latch:id', 'Create:field', 'Create:audit', 'Create:snapshot', 'Create:line', 'Aggregate:total')) {
    Test-Case "EXT12 fails closed and rolls back for $failure" {
        $fixture = New-LineFixture
        $fixture.Probe.RejectAt = $failure
        Assert-CrmError 'CRM006|CRM010' { Invoke-LineCommand $fixture }
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
        Assert-True (!$fixture.Probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    }
}

Test-Case 'EXT12 rejects competing registrations and a caller without the sales role' {
    $fixture = New-LineFixture
    $fixture.Probe.CompetingStep = $true
    Assert-CrmError 'CRM006' { Invoke-LineCommand $fixture }
    $fixture.Probe.CompetingStep = $false
    $fixture.Probe.HasRole = $false
    Assert-CrmError 'CRM006' { Invoke-LineCommand $fixture }
}

Test-Case 'EXT12 direct protected Create, Delete and aggregate Update remain denied' {
    $fixture = New-LineFixture
    $line = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunityline', $fixture.Root.InputParameters['LineId'])
    Assert-CrmError 'CRM010' { $fixture.Probe.CheckDirect('Create', $line) }
    Invoke-LineCommand $fixture
    Assert-CrmError 'CRM010' { $fixture.Probe.CheckDirect('Delete', $line) }
    $parent = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $fixture.Opportunity.Id)
    $parent.Attributes['vn_total'] = [Microsoft.Xrm.Sdk.Money]::new(0)
    Assert-CrmError 'CRM006' { $fixture.Probe.CheckDirect('Update', $parent) }
}



function Set-NativeDeleteMetadata($fixture) {
    $probe = $fixture.Probe
    $system = New-QualificationRow $probe 'systemuser' $probe.DeleteSystemUser @{
        isdisabled = $true; islicensed = $false; accessmode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
    }
    $creator = $system.ToEntityReference()
    $assemblyRow = New-QualificationRow $probe 'pluginassembly' ([Guid]::NewGuid()) @{
        name = 'Microsoft.Crm.ObjectModel'; publickeytoken = '31bf3856ad364e35'
    }
    $handler = New-QualificationRow $probe 'plugintype' ([Guid]::NewGuid()) @{
        typename = 'Microsoft.Crm.Extensibility.InternalOperationPlugin'; pluginassemblyid = $assemblyRow.ToEntityReference()
    }
    $message = New-QualificationRow $probe 'sdkmessage' ([Guid]::NewGuid()) @{ name = 'Delete' }
    $filter = New-QualificationRow $probe 'sdkmessagefilter' ([Guid]::NewGuid()) @{
        sdkmessageid = $message.ToEntityReference(); primaryobjecttypecode = 'vn_opportunityline'; createdby = $creator
    }
    New-QualificationRow $probe 'sdkmessageprocessingstep' $probe.DeleteWrapperStepId @{
        name = 'ObjectModel Implementation'; eventhandler = $handler.ToEntityReference()
        sdkmessageid = $message.ToEntityReference(); sdkmessagefilterid = $filter.ToEntityReference()
        ishidden = [Microsoft.Xrm.Sdk.BooleanManagedProperty]::new($true); rank = [int]0
        stage = [Microsoft.Xrm.Sdk.OptionSetValue]::new(30); mode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0)
        statecode = [Microsoft.Xrm.Sdk.OptionSetValue]::new(0); createdby = $creator
        # The DEV wrapper was provisioned through a distinct delegate; the creator remains SYSTEM.
        createdonbehalfby = [Microsoft.Xrm.Sdk.EntityReference]::new('systemuser', [Guid]::NewGuid())
    } | Out-Null
}

Test-Case 'EXT12 accepts the native SYSTEM Delete with a provisioning delegate and commits once as the caller' {
    $fixture = New-LineFixture
    $fixture.Probe.LiveCreateShape = $true
    Invoke-LineCommand $fixture
    Set-NativeDeleteMetadata $fixture
    Set-LineRemove $fixture
    $probe = $fixture.Probe
    $probe.DeleteContextUser = $probe.DeleteSystemUser
    $fixture.Root.InputParameters['ProductId'] = [Guid]::Empty
    $fixture.Root.InputParameters['Quantity'] = [decimal]0
    $fixture.Root.InputParameters['DiscountPercent'] = [decimal]0
    $lineId = $fixture.Root.InputParameters['LineId']
    $line = $probe.Rows[$lineId]
    Assert-CrmError 'CRM010' { $probe.CheckDirect('Delete', $line) }
    Invoke-LineCommand $fixture
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Aggregate')
    Assert-True (!$probe.Rows.ContainsKey($lineId))
    $saved = $probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($saved.Attributes['vn_commandsequence'] -eq 3 -and $saved.Attributes['vn_stage'].Value -eq 100000001)
    Assert-True ($saved.Attributes['vn_total'].Value -eq 0 -and $saved.Attributes['vn_maxdiscount'] -eq 0 -and $saved.Attributes['vn_probability'] -eq 30)
    Set-LineRemove $fixture
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Writes.Count -eq 0 -and $probe.Rows[$fixture.Opportunity.Id].RowVersion -eq $saved.RowVersion)
}

Test-Case 'EXT12 verifies a native Delete filter supplied as an environment object type code' {
    $fixture = New-LineFixture
    Invoke-LineCommand $fixture
    Set-LineRemove $fixture
    Set-NativeDeleteMetadata $fixture
    $probe = $fixture.Probe
    $probe.DeleteContextUser = $probe.DeleteSystemUser
    $wrapper = $probe.Rows[$probe.DeleteWrapperStepId]
    $filter = $probe.Rows[$wrapper.Attributes['sdkmessagefilterid'].Id]
    $filter.Attributes['primaryobjecttypecode'] = [NativeLineProbe]::LineObjectTypeCode + 1
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    $probe.Rows[$filter.Id].Attributes['primaryobjecttypecode'] = [NativeLineProbe]::LineObjectTypeCode
    Invoke-LineCommand $fixture
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Aggregate')
}

foreach ($failure in @('wrapper', 'creator', 'filter', 'assembly', 'principal', 'access', 'handler', 'initiator', 'line',
                       'root-parent', 'missing-image', 'parent-image', 'transaction', 'correlation', 'stale')) {
    Test-Case "EXT12 projected Delete rejects $failure and retains the Line" {
        $fixture = New-LineFixture
        Invoke-LineCommand $fixture
        Set-LineRemove $fixture
        Set-NativeDeleteMetadata $fixture
        $probe = $fixture.Probe
        $probe.DeleteContextUser = $probe.DeleteSystemUser
        $wrapper = $probe.Rows[$probe.DeleteWrapperStepId]
        $expectedError = 'CRM010'
        switch ($failure) {
            wrapper { $wrapper.Attributes['rank'] = [int]1 }
            creator { $wrapper.Attributes['createdby'] = $wrapper.Attributes['createdonbehalfby'] }
            filter { $probe.Rows[$wrapper.Attributes['sdkmessagefilterid'].Id].Attributes['primaryobjecttypecode'] = 'vn_opportunity' }
            assembly {
                $nativeHandler = $probe.Rows[$wrapper.Attributes['eventhandler'].Id]
                $probe.Rows[$nativeHandler.Attributes['pluginassemblyid'].Id].Attributes['publickeytoken'] = '10dd165875ed87b4'
            }
            principal { $probe.Rows[$probe.DeleteSystemUser].Attributes['isdisabled'] = $false }
            access { $probe.DeleteAccessDenied = $true; $expectedError = 'CRM006' }
            handler {
                $rootStep = $probe.Rows[$fixture.Root.OwningExtension.Id]
                $alternate = New-QualificationRow $probe 'sdkmessageprocessingstep' ([Guid]::NewGuid()) @{
                    sdkmessageid = $rootStep.Attributes['sdkmessageid']; eventhandler = $wrapper.Attributes['eventhandler']
                    stage = $rootStep.Attributes['stage']; mode = $rootStep.Attributes['mode']; statecode = $rootStep.Attributes['statecode']
                }
                $probe.DeleteApiExtension = $alternate.ToEntityReference()
            }
            'missing-image' { $probe.RejectAt = 'Delete:missing-image'; $expectedError = 'CRM006' }
            stale { $fixture.Root.InputParameters['ExpectedRowVersion'] = '42'; $expectedError = 'CRM021' }
            default { $probe.RejectAt = "Delete:$failure" }
        }
        $before = $probe.Rows[$fixture.Opportunity.Id]
        Assert-CrmError $expectedError { Invoke-LineCommand $fixture }
        Assert-True ($probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
        $saved = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($saved.RowVersion -eq $before.RowVersion -and $saved.Attributes['vn_commandsequence'] -eq 2)
    }
}


foreach ($alternate in @('vn_InternalWriterId', 'vn_IntegrityReaderId')) {
    Test-Case "EXT12 traces and rejects the live Delete identity shape with $alternate as the different user" {
        $fixture = New-LineFixture
        $fixture.Probe.LiveCreateShape = $true
        Invoke-LineCommand $fixture
        Set-LineRemove $fixture
        $probe = $fixture.Probe
        Set-NativeDeleteMetadata $fixture
        $probe.DeleteContextUser = $probe.Configuration[$alternate]
        $caller = $fixture.Root.InitiatingUserId
        $version = $fixture.Root.InputParameters['ExpectedRowVersion']
        $id = $fixture.Root.InputParameters['LineId']
        $expectedTotal = $probe.Rows[$fixture.Opportunity.Id].Attributes['vn_total'].Value
        Assert-CrmError 'CRM010: This operation requires an authorized CRM server command' { Invoke-LineCommand $fixture }

        $trace = $probe.Traces -join ' '
        Assert-True ($trace.Contains('WriterMatches=False; CallerMatchesAncestor=True; WriterProjection=False'))
        Assert-True ($trace.Contains('EXT12 caller or executing writer does not match'))
        foreach ($label in @('issuing API', 'receiving API ancestor')) {
            Assert-True ($trace.Contains("EXT12 Delete identity at $($label). Message=vn_EditOpportunityLine; Stage=30; ExpectedCallerServiceUserId=$caller; UserId=$caller; InitiatingUserId=$caller"))
        }
        foreach ($frame in @(
            @{ Label = 'receiving SalesGuard'; Stage = 20; Step = $probe.DeleteStepId }
            @{ Label = 'receiving native wrapper'; Stage = 30; Step = $probe.DeleteWrapperStepId }
        )) {
            Assert-True ($trace.Contains("EXT12 Delete identity at $($frame.Label). Message=Delete; Stage=$($frame.Stage); ExpectedCallerServiceUserId=$caller; UserId=$($probe.DeleteContextUser); InitiatingUserId=$caller; ExtensionTable=sdkmessageprocessingstep; ExtensionId=$($frame.Step)"))
        }
        Assert-True (!$trace.Contains($id.ToString()))
        Assert-True (($probe.Writes -join ',') -eq 'Latch')
        Assert-True ($probe.Rows.ContainsKey($id))
        $saved = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($saved.RowVersion -eq $version -and $saved.Attributes['vn_commandsequence'] -eq 2)
        Assert-True ($saved.Attributes['vn_total'].Value -eq $expectedTotal)
    }
}


foreach ($status in @(100000000, 100000001, 100000002)) {
    Test-Case "EXT12 invalidates the current Request for result $status and preserves history" {
        $fixture = New-LineFixture
        $probe = $fixture.Probe
        $probe.ProjectApprovalWriter = $status -eq 100000001
        $request = Set-LineApproval $fixture $status
        Invoke-LineCommand $fixture
        $expected = if ($status -eq 100000002) { 100000002 } else { 100000003 }
        Assert-True ($probe.Rows[$request.Id].Attributes['vn_result'].Value -eq $expected)
        Assert-True ($null -eq $probe.Rows[$fixture.Opportunity.Id].Attributes['vn_currentapproval'])
        Assert-True (($probe.Writes.Contains('Request')) -eq ($status -ne 100000002))
    }
}

Test-Case 'EXT12 Remove supersedes the eligible current Request after Delete' {
    $fixture = New-LineFixture
    Invoke-LineCommand $fixture
    $probe = $fixture.Probe
    $request = Set-LineApproval $fixture 100000001
    Set-LineRemove $fixture
    Invoke-LineCommand $fixture
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Request,Aggregate')
    Assert-True ($probe.Rows[$request.Id].Attributes['vn_result'].Value -eq 100000003)
    Assert-True ($null -eq $probe.Rows[$fixture.Opportunity.Id].Attributes['vn_currentapproval'])
}

Test-Case 'EXT12 absent or cross-parent Remove keeps a Rejected Request current' {
    $fixture = New-LineFixture
    Set-LineRemove $fixture
    $probe = $fixture.Probe
    $request = Set-LineApproval $fixture 100000002
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    New-QualificationRow $probe 'vn_opportunityline' $fixture.Root.InputParameters['LineId'] @{
        vn_opportunity = [Microsoft.Xrm.Sdk.EntityReference]::new('vn_opportunity', [Guid]::NewGuid())
    } | Out-Null
    Assert-CrmError 'CRM010' { Invoke-LineCommand $fixture }
    Assert-True ($probe.Writes.Count -eq 0 -and $probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
    Assert-True ($probe.Rows[$fixture.Opportunity.Id].Attributes['vn_currentapproval'].Id -eq $request.Id)
    Assert-True ($probe.Rows[$request.Id].Attributes['vn_result'].Value -eq 100000002)
}

foreach ($failure in @('Request:writer','Request:parent-image','Request:result','Aggregate:field','ProgressReadback')) {
    Test-Case "EXT12 restores the prior Request, pointer and Line set after $failure" {
        $fixture = New-LineFixture
        $probe = $fixture.Probe
        $request = Set-LineApproval $fixture 100000000
        if ($failure -eq 'ProgressReadback') { $probe.DropProgress = $true } else { $probe.RejectAt = $failure }
        Assert-CrmError 'CRM006|CRM013' { Invoke-LineCommand $fixture }
        $saved = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($saved.RowVersion -eq '42' -and $saved.Attributes['vn_currentapproval'].Id -eq $request.Id)
        Assert-True ($probe.Rows[$request.Id].Attributes['vn_result'].Value -eq 100000000)
        Assert-True (!$probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    }
}

Test-Case 'EXT12 rejects stale versions both before and during the conditional SDK update' {
    $fixture = New-LineFixture
    $fixture.Root.InputParameters['ExpectedRowVersion'] = '41'
    Assert-CrmError 'CRM021' { Invoke-LineCommand $fixture }
    $fixture.Root.InputParameters['ExpectedRowVersion'] = '42'
    $fixture.Probe.ConcurrencyRace = $true
    Assert-CrmError 'CRM021' { Invoke-LineCommand $fixture }
    Assert-True ($fixture.Probe.Writes.Count -eq 0 -and $fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '42')
    $fixture.Probe.ConcurrencyRace = $false
    Invoke-LineCommand $fixture
    $fixture.Root.InputParameters['LineId'] = [Guid]::NewGuid()
    Assert-CrmError 'CRM021' { Invoke-LineCommand $fixture }
    Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_commandsequence'] -eq 2)
}

Test-Case 'EXT12 aggregate cap rolls back a second Add after the Line mutation' {
    $fixture = New-LineFixture
    $probe = $fixture.Probe
    $fixture.Product.Attributes['vn_unitprice'] = [Microsoft.Xrm.Sdk.Money]::new(100000)
    $fixture.Root.InputParameters['Quantity'] = [decimal]6000
    $fixture.Root.InputParameters['DiscountPercent'] = [decimal]0
    Invoke-LineCommand $fixture
    $first = $fixture.Root.InputParameters['LineId']
    $fixture.Root.InputParameters['ExpectedRowVersion'] = $probe.Rows[$fixture.Opportunity.Id].RowVersion
    $fixture.Root.InputParameters['LineId'] = [Guid]::NewGuid()
    Assert-CrmError 'CRM009' { Invoke-LineCommand $fixture }
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Create')
    Assert-True ($probe.Rows.ContainsKey($first) -and !$probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    Assert-True ($probe.Rows[$fixture.Opportunity.Id].Attributes['vn_total'].Value -eq 600000000)
}

Test-Case 'EXT12 leaves a prior Remove committed if a later Add has invalid inputs' {
    $fixture = New-LineFixture
    Invoke-LineCommand $fixture
    Set-LineRemove $fixture
    Invoke-LineCommand $fixture
    $fixture.Root.InputParameters['Operation'] = 'Add'
    $fixture.Root.InputParameters['ProductId'] = $fixture.Product.Id
    $fixture.Root.InputParameters['LineId'] = [Guid]::NewGuid()
    $fixture.Root.InputParameters['ExpectedRowVersion'] = $fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion
    foreach ($invalid in @(@{ Q = [decimal]0; D = [decimal]10 }, @{ Q = [decimal]3.0001; D = [decimal]10 }, @{ Q = [decimal]3; D = [decimal]30.01 })) {
        $fixture.Root.InputParameters['Quantity'] = $invalid.Q
        $fixture.Root.InputParameters['DiscountPercent'] = $invalid.D
        Assert-CrmError 'CRM008' { Invoke-LineCommand $fixture }
    }
    Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_total'].Value -eq 0)
}


foreach ($shape in @('live SDK defaults', 'explicit nulls')) {
    Test-Case "EXT12 Remove accepts $shape through the full native pipeline" {
        $fixture = New-LineFixture
        $fixture.Probe.LiveCreateShape = $true
        $fixture.Product.Attributes['vn_unitprice'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]120.5000)
        Invoke-LineCommand $fixture
        $probe = $fixture.Probe
        $lineId = $fixture.Root.InputParameters['LineId']
        $before = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($before.Attributes['vn_total'].Value -eq [decimal]325.35)
        Assert-True ($before.Attributes['vn_commandsequence'] -eq 2)

        $request = Set-LineApproval $fixture 100000001
        Set-LineRemove $fixture
        $parameters = $fixture.Root.InputParameters
        if ($shape -eq 'live SDK defaults') {
            $parameters['ProductId'] = [Guid]::Empty
            $parameters['Quantity'] = [decimal]::Zero
            $parameters['DiscountPercent'] = [decimal]::Zero
        } else {
            $parameters['ProductId'] = $null
            $parameters['Quantity'] = $null
            $parameters['DiscountPercent'] = $null
        }
        Invoke-LineCommand $fixture

        Assert-True (($probe.Writes -join ',') -eq 'Latch,Delete,Request,Aggregate')
        Assert-True (!$probe.Rows.ContainsKey($lineId))
        $after = $probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($after.Attributes['vn_commandsequence'] -eq 3)
        Assert-True ($after.Attributes['vn_total'].Value -eq 0 -and $after.Attributes['vn_maxdiscount'] -eq 0)
        Assert-True ($after.Attributes['vn_stage'].Value -eq 100000001 -and $after.Attributes['vn_probability'] -eq 30)
        Assert-True ($null -eq $after.Attributes['vn_currentapproval'])
        Assert-True ($probe.Rows[$request.Id].Attributes['vn_result'].Value -eq 100000003)

        if ($shape -eq 'live SDK defaults') {
            $trace = $probe.Traces -join ' '
            Assert-True ($trace.Contains('ProductId. Present=True; Type=Guid; Default=True'))
            Assert-True ($trace.Contains('Quantity. Present=True; Type=Decimal; Default=True'))
            Assert-True ($trace.Contains('DiscountPercent. Present=True; Type=Decimal; Default=True'))
        }
    }
}

foreach ($invalid in @(
    @{ Name = 'ProductId'; Case = 'a nonempty GUID'; Value = [Guid]::NewGuid() }
    @{ Name = 'Quantity'; Case = 'a nonzero decimal'; Value = [decimal]1 }
    @{ Name = 'DiscountPercent'; Case = 'a nonzero decimal'; Value = [decimal]1 }
    @{ Name = 'ProductId'; Case = 'zero of the wrong SDK type'; Value = [decimal]0 }
    @{ Name = 'Quantity'; Case = 'an empty GUID'; Value = [Guid]::Empty }
    @{ Name = 'Quantity'; Case = 'integer zero'; Value = [int]0 }
    @{ Name = 'DiscountPercent'; Case = 'integer zero'; Value = [int]0 }
)) {
    Test-Case "EXT12 Remove rejects $($invalid.Name) with $($invalid.Case) before any write" {
        $fixture = New-LineFixture
        Invoke-LineCommand $fixture
        Set-LineRemove $fixture
        $version = $fixture.Root.InputParameters['ExpectedRowVersion']
        $fixture.Root.InputParameters[$invalid.Name] = $invalid.Value
        Assert-CrmError 'CRM010: Product, Quantity and Discount Percent are Add parameters' { Invoke-LineCommand $fixture }
        Assert-True ($fixture.Probe.Writes.Count -eq 0)
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].RowVersion -eq $version)
        Assert-True ($fixture.Probe.Rows.ContainsKey($fixture.Root.InputParameters['LineId']))
    }
}

Test-Case 'EXT12 Add continues to reject a default Product GUID and zero quantity' {
    $fixture = New-LineFixture
    $fixture.Root.InputParameters['ProductId'] = [Guid]::Empty
    Assert-CrmError 'CRM008: An active Product is required' { Invoke-LineCommand $fixture }
    $fixture.Root.InputParameters['ProductId'] = $fixture.Product.Id
    $fixture.Root.InputParameters['Quantity'] = [decimal]::Zero
    Assert-CrmError 'CRM008: Quantity must be positive' { Invoke-LineCommand $fixture }
    Assert-True ($fixture.Probe.Writes.Count -eq 0)
}


$approvalHandler = $assembly.CreateInstance('vn_crm.s.CustomApi.ManageDealApproval')

function New-ApprovalFixture {
    $fixture = New-LineFixture
    $probe = $fixture.Probe
    $opp = $fixture.Opportunity
    $root = $fixture.Root
    $root.MessageName = 'vn_ManageDealApproval'
    $root.CorrelationId = [Guid]::NewGuid()
    $step = $probe.Rows[$root.OwningExtension.Id]
    $probe.Rows[$step.Attributes['sdkmessageid'].Id].Attributes['name'] = $root.MessageName
    $probe.Rows[$step.Attributes['eventhandler'].Id].Attributes['typename'] = 'vn_crm.s.CustomApi.ManageDealApproval'
    $root.InputParameters.Clear()
    $root.InputParameters['Target'] = $opp.ToEntityReference()
    $root.InputParameters['Operation'] = 'Submit'
    $root.InputParameters['ExpectedRowVersion'] = 'W/"42"'
    $opp.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000002)
    $opp.Attributes['vn_total'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]50000)
    $opp.Attributes['vn_maxdiscount'] = [decimal]10
    $fixture['Line'] = New-QualificationRow $probe 'vn_opportunityline' ([Guid]::NewGuid()) @{
        vn_opportunity = $opp.ToEntityReference()
        vn_netamount = $opp.Attributes['vn_total']; vn_discountpercent = [decimal]10
        ownerid = $opp.Attributes['ownerid']; owningbusinessunit = $opp.Attributes['owningbusinessunit']
        transactioncurrencyid = $opp.Attributes['transactioncurrencyid']
    }
    $manager = New-QualificationRow $probe 'systemuser' ([Guid]::NewGuid()) @{
        isdisabled = $false; businessunitid = $opp.Attributes['owningbusinessunit']
        azureactivedirectoryobjectid = [Guid]::NewGuid()
    }
    $probe.ApprovalManager = $manager.Id
    $probe.Rows[$opp.Attributes['ownerid'].Id].Attributes['parentsystemuserid'] = $manager.ToEntityReference()
    $fixture['Manager'] = $manager
    return $fixture
}

function Invoke-Approval($fixture) { $fixture.Probe.Run($approvalHandler) }

function Set-ApprovalCancel($fixture) {
    $probe = $fixture.Probe
    $requestId = $fixture.Root.OutputParameters['RequestId']
    $fixture.Root.CorrelationId = [Guid]::NewGuid()
    $fixture.Root.InputParameters['Operation'] = 'Cancel'
    $fixture.Root.InputParameters['RequestId'] = $requestId
    $fixture.Root.InputParameters['ExpectedRowVersion'] = $probe.Rows[$fixture.Opportunity.Id].RowVersion
    $probe.SalesAdmin = $true
    return $requestId
}

function Assert-NoInitialApprovalWrite($fixture) {
    $probe = $fixture.Probe
    $saved = $probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($saved.RowVersion -eq '42' -and $saved.Attributes['vn_commandsequence'] -eq 1)
    Assert-True ($null -eq $saved.Attributes['vn_currentapproval'])
    Assert-True (@($probe.Rows.Values | Where-Object LogicalName -eq 'vn_approvalrequest').Count -eq 0)
    Assert-True ($fixture.Root.OutputParameters.Count -eq 0)
}

Test-Case 'EXT13 Submit and Cancel dispatch three guarded writes and verify persisted snapshots' {
    foreach ($projection in $false, $true) {
        $fixture = New-ApprovalFixture
        $probe = $fixture.Probe
        $probe.ProjectApprovalWriter = $projection
        $probe.LiveCreateShape = $true
        Invoke-Approval $fixture
        $requestId = $fixture.Root.OutputParameters['RequestId']
        $saved = $probe.Rows[$fixture.Opportunity.Id]
        $request = $probe.Rows[$requestId]
        Assert-True (($probe.Writes -join ',') -eq 'Latch,Request,Pointer')
        Assert-True ($fixture.Root.OutputParameters['Accepted'] -eq $true -and $fixture.Root.OutputParameters['Result'] -eq 100000000)
        Assert-True ($fixture.Root.OutputParameters['CorrelationId'] -eq $fixture.Root.CorrelationId.ToString('D'))
        Assert-True ($saved.Attributes['vn_currentapproval'].Id -eq $requestId -and $saved.Attributes['vn_commandsequence'] -eq 2)
        Assert-True ($request.Attributes['vn_approver'].Id -eq $fixture.Manager.Id -and $request.Attributes['vn_total'].Value -eq [decimal]50000)
        Assert-True ($request.Attributes['vn_dealowner'].Id -eq $saved.Attributes['ownerid'].Id)

        Set-ApprovalCancel $fixture | Out-Null
        Invoke-Approval $fixture
        $saved = $probe.Rows[$fixture.Opportunity.Id]
        $cancelled = $probe.Rows[$requestId]
        Assert-True (($probe.Writes -join ',') -eq 'Latch,Request,Pointer')
        Assert-True ($fixture.Root.OutputParameters['RequestId'] -eq $requestId -and $fixture.Root.OutputParameters['Result'] -eq 100000005)
        Assert-True ($null -eq $saved.Attributes['vn_currentapproval'] -and $saved.Attributes['vn_commandsequence'] -eq 3)
        Assert-True ($cancelled.Attributes['vn_result'].Value -eq 100000005 -and $cancelled.Attributes['vn_approver'].Id -eq $fixture.Manager.Id)
        Assert-True ($cancelled.Attributes['vn_submittedon'] -eq $request.Attributes['vn_submittedon'])

        $fixture.Root.CorrelationId = [Guid]::NewGuid()
        $fixture.Root.InputParameters['Operation'] = 'Submit'
        $fixture.Root.InputParameters.Remove('RequestId') | Out-Null
        $fixture.Root.InputParameters['ExpectedRowVersion'] = $saved.RowVersion
        $probe.SalesAdmin = $false
        Invoke-Approval $fixture
        Assert-True ($fixture.Root.OutputParameters['RequestId'] -ne $requestId)
    }
}

Test-Case 'EXT13 Submit rejects missing role, technical callers and missing parent permissions' {
    foreach ($failure in 'HasRole', 'ParentWrite', 'ParentAppendTo', 'Worker', 'Writer', 'Reader', 'SalesAdmin') {
        $fixture = New-ApprovalFixture
        switch ($failure) {
            'Worker' { $fixture.Probe.Configuration['vn_AutomationWorkerId'] = $fixture.Root.UserId }
            'Writer' { $fixture.Probe.Configuration['vn_InternalWriterId'] = $fixture.Root.UserId }
            'Reader' { $fixture.Probe.Configuration['vn_IntegrityReaderId'] = $fixture.Root.UserId }
            'SalesAdmin' { $fixture.Probe.SalesAdmin = $true }
            default { $fixture.Probe.$failure = $false }
        }
        Assert-CrmError 'CRM006' { Invoke-Approval $fixture }
        Assert-NoInitialApprovalWrite $fixture
    }
}

Test-Case 'EXT13 uses the owner native Manager and rejects missing or ineligible routing' {
    foreach ($failure in 'Missing', 'Self', 'Disabled', 'Foreign', 'Application', 'Technical', 'Role', 'Read') {
        $fixture = New-ApprovalFixture
        $manager = $fixture.Manager
        $owner = $fixture.Probe.Rows[$fixture.Opportunity.Attributes['ownerid'].Id]
        switch ($failure) {
            'Missing' { $owner.Attributes.Remove('parentsystemuserid') | Out-Null }
            'Self' { $owner.Attributes['parentsystemuserid'] = $owner.ToEntityReference() }
            'Disabled' { $manager.Attributes['isdisabled'] = $true }
            'Foreign' { $manager.Attributes['businessunitid'] = [Microsoft.Xrm.Sdk.EntityReference]::new('businessunit', [Guid]::NewGuid()) }
            'Application' { $manager.Attributes['applicationid'] = [Guid]::NewGuid() }
            'Technical' { $fixture.Probe.Configuration['vn_AutomationWorkerId'] = $manager.Id }
            'Role' { $fixture.Probe.ManagerRole = $false }
            'Read' { $fixture.Probe.ManagerRead = $false }
        }
        Assert-CrmError 'CRM013' { Invoke-Approval $fixture }
        Assert-NoInitialApprovalWrite $fixture
    }
}

Test-Case 'EXT13 distinguishes stage, amount and maximum Discount threshold' {
    $fixture = New-ApprovalFixture
    $fixture.Opportunity.Attributes['vn_stage'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001)
    Assert-CrmError 'CRM013.*Propose or Close' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture

    $fixture = New-ApprovalFixture
    $fixture.Line.Attributes['vn_netamount'] = [Microsoft.Xrm.Sdk.Money]::new([decimal]49999.99)
    $fixture.Opportunity.Attributes['vn_total'] = $fixture.Line.Attributes['vn_netamount']
    Assert-CrmError 'CRM022' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture
    $fixture.Probe.Rows[$fixture.Line.Id].Attributes['vn_discountpercent'] = [decimal]10.01
    $fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_maxdiscount'] = [decimal]10.01
    Invoke-Approval $fixture
    Assert-True ($fixture.Root.OutputParameters['Result'] -eq 100000000)
}

Test-Case 'EXT13 refuses Submit while a current Pending, Approved or Rejected Request exists' {
    foreach ($status in 100000000, 100000001, 100000002) {
        $fixture = New-ApprovalFixture
        $request = Set-LineApproval $fixture $status
        Assert-CrmError 'CRM013.*current approval request already exists' { Invoke-Approval $fixture }
        Assert-True ($fixture.Probe.Writes.Count -eq 0 -and $fixture.Probe.Rows[$request.Id].Attributes['vn_result'].Value -eq $status)
        Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_currentapproval'].Id -eq $request.Id)
    }
}

Test-Case 'EXT13 maps stale RowVersion and the conditional SDK race to CRM021' {
    $fixture = New-ApprovalFixture
    $fixture.Root.InputParameters['ExpectedRowVersion'] = '41'
    Assert-CrmError 'CRM021' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture
    $fixture.Root.InputParameters['ExpectedRowVersion'] = '42'
    $fixture.Probe.ConcurrencyRace = $true
    Assert-CrmError 'CRM021' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture

    $fixture.Probe.ConcurrencyRace = $false
    Invoke-Approval $fixture
    $requestId = $fixture.Root.OutputParameters['RequestId']
    $fixture.Root.CorrelationId = [Guid]::NewGuid()
    Assert-CrmError 'CRM021' { Invoke-Approval $fixture }
    Assert-True ($fixture.Probe.Rows[$fixture.Opportunity.Id].Attributes['vn_currentapproval'].Id -eq $requestId)
    Assert-True (@($fixture.Probe.Rows.Values | Where-Object LogicalName -eq 'vn_approvalrequest').Count -eq 1)
}

Test-Case 'EXT13 Cancel denies wrong roles, historical GUIDs, terminal Requests and invalid pre-images' {
    foreach ($failure in 'Role', 'Historical', 'Approved', 'Rejected', 'Image', 'Stale') {
        $fixture = New-ApprovalFixture
        Invoke-Approval $fixture
        $id = Set-ApprovalCancel $fixture
        $saved = $fixture.Probe.Rows[$id]
        switch ($failure) {
            'Role' { $fixture.Probe.SalesAdmin = $false }
            'Historical' {
                $historical = New-QualificationRow $fixture.Probe 'vn_approvalrequest' ([Guid]::NewGuid()) @{}
                $fixture.Root.InputParameters['RequestId'] = $historical.Id
            }
            'Approved' { $saved.Attributes['vn_result'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000001) }
            'Rejected' { $saved.Attributes['vn_result'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000002) }
            'Image' { $fixture.Probe.RejectAt = 'Request:parent-image' }
            'Stale' { $fixture.Root.InputParameters['ExpectedRowVersion'] = '42' }
        }
        $code = if ($failure -eq 'Stale') { 'CRM021' } else { 'CRM013|CRM006' }
        Assert-CrmError $code { Invoke-Approval $fixture }
        Assert-True ($fixture.Probe.Rows[$id].Attributes['vn_result'].Value -eq $saved.Attributes['vn_result'].Value)
        $parent = $fixture.Probe.Rows[$fixture.Opportunity.Id]
        Assert-True ($parent.RowVersion -eq '44' -and $parent.Attributes['vn_currentapproval'].Id -eq $id)
    }
}

Test-Case 'EXT13 rejects forged children and rolls back the latch, Request and pointer' {
    foreach ($failure in 'Latch:root', 'Latch:caller', 'Request:writer', 'Request:correlation',
        'Request:approval-owner', 'Request:approval-manager', 'Request:result', 'Request:saved-snapshot',
        'Pointer:approval-pointer', 'Pointer:field', 'Pointer:transaction', 'Pointer:root-parent', 'Pointer:saved-pointer') {
        $fixture = New-ApprovalFixture
        $fixture.Probe.RejectAt = $failure
        Assert-CrmError 'CRM013|CRM006' { Invoke-Approval $fixture }
        Assert-NoInitialApprovalWrite $fixture
    }
    $fixture = New-ApprovalFixture
    $fixture.Probe.CompetingStep = $true
    Assert-CrmError 'CRM013' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture

    $fixture = New-ApprovalFixture
    Invoke-Approval $fixture
    $id = Set-ApprovalCancel $fixture
    $fixture.Probe.RejectAt = 'Pointer:field'
    Assert-CrmError 'CRM013|CRM006' { Invoke-Approval $fixture }
    Assert-True ($fixture.Probe.Rows[$id].Attributes['vn_result'].Value -eq 100000000)
    $parent = $fixture.Probe.Rows[$fixture.Opportunity.Id]
    Assert-True ($parent.RowVersion -eq '44' -and $parent.Attributes['vn_currentapproval'].Id -eq $id)
}

Test-Case 'PL02 denies direct Approval Request writes and pointer writes even for the Internal Writer' {
    $fixture = New-ApprovalFixture
    Invoke-Approval $fixture
    $requestId = $fixture.Root.OutputParameters['RequestId']
    $request = [Microsoft.Xrm.Sdk.Entity]::new('vn_approvalrequest', $requestId)
    $request.Attributes['vn_result'] = [Microsoft.Xrm.Sdk.OptionSetValue]::new(100000005)
    $parent = [Microsoft.Xrm.Sdk.Entity]::new('vn_opportunity', $fixture.Opportunity.Id)
    $parent.Attributes['vn_currentapproval'] = $null
    foreach ($writer in $false, $true) {
        foreach ($message in 'Create','Update','Delete') {
            Assert-CrmError 'CRM013' { $fixture.Probe.CheckDirect($message, $request, $writer) }
        }
        Assert-CrmError 'CRM006' { $fixture.Probe.CheckDirect('Update', $parent, $writer) }
    }
}

Test-Case 'EXT13 rejects wrong SDK types, unwanted parameters and an absent Cancel RequestId' {
    foreach ($name in 'RequestId', 'Outcome', 'ResponderEntraId', 'Comments', 'ExpectedRowVersion') {
        $fixture = New-ApprovalFixture
        $fixture.Root.InputParameters[$name] = [Guid]::NewGuid()
        Assert-CrmError 'CRM013|CRM021' { Invoke-Approval $fixture }
        Assert-NoInitialApprovalWrite $fixture
    }
    $fixture = New-ApprovalFixture
    $fixture.Root.InputParameters['Operation'] = 'Cancel'
    Assert-CrmError 'CRM013.*valid RequestId' { Invoke-Approval $fixture }
    Assert-NoInitialApprovalWrite $fixture
}
Test-Case 'EXT13 Submit accepts an empty optional RequestId' {
    $fixture = New-ApprovalFixture
    $fixture.Root.InputParameters['RequestId'] = [Guid]::Empty

    Invoke-Approval $fixture

    Assert-True ($fixture.Root.OutputParameters['RequestId'] -ne [Guid]::Empty)
    Assert-True ($fixture.Root.OutputParameters['Accepted'] -eq $true)
    Assert-True ($fixture.Root.OutputParameters['Result'] -eq 100000000)
}

function Set-LineApprovalCommand($fixture, $parent) {
    $root = $fixture.Root
    $root.CorrelationId = [Guid]::NewGuid()
    $root.MessageName = 'vn_EditOpportunityLine'
    $step = $fixture.Probe.Rows[$root.OwningExtension.Id]
    $fixture.Probe.Rows[$step.Attributes['sdkmessageid'].Id].Attributes['name'] = $root.MessageName
    $fixture.Probe.Rows[$step.Attributes['eventhandler'].Id].Attributes['typename'] = 'vn_crm.s.CustomApi.EditOpportunityLine'
    $root.InputParameters.Clear()
    $root.InputParameters['Target'] = $parent.ToEntityReference()
    $root.InputParameters['ExpectedRowVersion'] = $parent.RowVersion
}

Test-Case 'EXT12 supersedes the actual Pending Request committed by EXT13 Submit' {
    $fixture = New-ApprovalFixture
    Invoke-Approval $fixture
    $probe = $fixture.Probe
    $requestId = $fixture.Root.OutputParameters['RequestId']
    $parent = $probe.Rows[$fixture.Opportunity.Id]
    Set-LineApprovalCommand $fixture $parent
    $fixture.Root.InputParameters['Operation'] = 'Add'
    $fixture.Root.InputParameters['LineId'] = [Guid]::NewGuid()
    $fixture.Root.InputParameters['ProductId'] = $fixture.Product.Id
    $fixture.Root.InputParameters['Quantity'] = [decimal]1
    $fixture.Root.InputParameters['DiscountPercent'] = [decimal]0
    Invoke-LineCommand $fixture
    Assert-True (($probe.Writes -join ',') -eq 'Latch,Create,Request,Aggregate')
    Assert-True ($probe.Rows[$requestId].Attributes['vn_result'].Value -eq 100000003)
    Assert-True ($null -eq $probe.Rows[$parent.Id].Attributes['vn_currentapproval'])
    Assert-True ($probe.Rows[$requestId].Attributes['vn_total'].Value -eq [decimal]50000)
}

Test-Case 'EXT13 RecordDecision never persists a decision based on Worker and responder inputs' {
    foreach ($failure in 'NonWorker', 'NonApplication', 'WrongResponder', 'Historical', 'Snapshot', 'DisabledManager', 'Unverified') {
        $fixture = New-ApprovalFixture
        Invoke-Approval $fixture
        $id = $fixture.Root.OutputParameters['RequestId']
        $probe = $fixture.Probe
        $fixture.Root.CorrelationId = [Guid]::NewGuid()
        $inputs = $fixture.Root.InputParameters
        $inputs.Remove('ExpectedRowVersion') | Out-Null
        $inputs['Operation'] = 'RecordDecision'
        $inputs['RequestId'] = $id
        $inputs['Outcome'] = 'Approve'
        $inputs['ResponderEntraId'] = $fixture.Manager.Attributes['azureactivedirectoryobjectid'].ToString()
        if ($failure -ne 'NonWorker') { $probe.Configuration['vn_AutomationWorkerId'] = $fixture.Root.UserId }
        if ($failure -ne 'NonApplication') { $probe.Rows[$fixture.Root.UserId].Attributes['applicationid'] = [Guid]::NewGuid() }
        switch ($failure) {
            'WrongResponder' { $inputs['ResponderEntraId'] = [Guid]::NewGuid().ToString() }
            'Historical' { $inputs['RequestId'] = [Guid]::NewGuid() }
            'Snapshot' { $probe.Rows[$id].Attributes['vn_maxdiscount'] = [decimal]9 }
            'DisabledManager' { $fixture.Manager.Attributes['isdisabled'] = $true }
        }
        $error = if ($failure -eq 'Unverified') { 'CRM013.*response verification is not available' } else { 'CRM013' }
        Assert-CrmError $error { Invoke-Approval $fixture }
        Assert-True ($probe.Writes.Count -eq 0 -and $fixture.Root.OutputParameters.Count -eq 0)
        Assert-True ($probe.Rows[$id].Attributes['vn_result'].Value -eq 100000000)
        Assert-True ($probe.Rows[$fixture.Opportunity.Id].RowVersion -eq '44')
    }
}

$passed = @($results | Where-Object { $_ }).Count
$failed = $results.Count - $passed
Write-Output "Server regression results: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
