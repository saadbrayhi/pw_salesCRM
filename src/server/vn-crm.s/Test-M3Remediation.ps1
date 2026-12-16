# Run with Windows PowerShell after building Release.
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot 'vn-crm.s/bin/Release'
Add-Type -Path (Join-Path $release 'Microsoft.Xrm.Sdk.dll')
Add-Type -AssemblyName System.ServiceModel
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $release 'vn-crm.s.dll'))
$flags = [Reflection.BindingFlags]'Static, Public, NonPublic'
$correlation = [Guid]::NewGuid()

function Get-Method($type, $name) {
    $assembly.GetType('vn_crm.s.' + $type, $true).GetMethod($name, $flags)
}

function Assert-True($value, $scenario) {
    if (-not $value) { throw "Failed: $scenario" }
}

$budget = Get-Method 'Domain.OpportunityRules' 'ValidateBudget'
$budget.Invoke($null, @($null, $correlation))
$budget.Invoke($null, @([decimal]0, $correlation))
$budget.Invoke($null, @([decimal]123.45, $correlation))
try {
    $budget.Invoke($null, @([decimal]-1, $correlation))
    throw 'Negative Budget was accepted.'
} catch {
    Assert-True ($_.Exception.InnerException.Message -match 'CRM008.*Budget') 'Negative Budget error'
}

$fields = Get-Method 'Security.ProtectedOperationScope' 'HasQualificationFields'
$lead = New-Object Microsoft.Xrm.Sdk.Entity('vn_lead')
foreach ($name in 'vn_account','vn_contact','vn_opportunity','vn_qualifiedon','statecode','statuscode') {
    $lead.Attributes[$name] = 'value'
}
Assert-True ($fields.Invoke($null, @($lead, 'Update', $false))) 'Lead full shape'
$lead.Attributes.Remove('statecode') | Out-Null
Assert-True (-not $fields.Invoke($null, @($lead, 'Update', $false))) 'Lead root requires full shape'
Assert-True ($fields.Invoke($null, @($lead, 'Update', $true))) 'Lead split shape'
$lead.Attributes['ownerid'] = 'value'
Assert-True (-not $fields.Invoke($null, @($lead, 'Update', $true))) 'Lead unexpected owner field'

$bpf = New-Object Microsoft.Xrm.Sdk.Entity('vn_opportunitysalesprocess')
foreach ($name in 'bpf_vn_opportunityid','activestageid','traversedpath') {
    $bpf.Attributes[$name] = 'value'
}
Assert-True ($fields.Invoke($null, @($bpf, 'Create', $false))) 'BPF create shape'
Assert-True (-not $fields.Invoke($null, @($bpf, 'Update', $false))) 'BPF wrong operation'
$bpf.Attributes['statecode'] = 'value'
Assert-True (-not $fields.Invoke($null, @($bpf, 'Create', $false))) 'BPF unexpected state field'

$opportunity = New-Object Microsoft.Xrm.Sdk.Entity('vn_opportunity')
$opportunity.Attributes['vn_originatinglead'] = 'value'
$opportunity.Attributes['vn_budget'] = 'value'
Assert-True ($fields.Invoke($null, @($opportunity, 'Create', $false))) 'Opportunity allowlisted optional Budget'
$opportunity.Attributes['vn_currentapproval'] = 'value'
Assert-True (-not $fields.Invoke($null, @($opportunity, 'Create', $false))) 'Opportunity unexpected approval field'

$price = Get-Method 'Domain.PricingService' 'CalculateLine'
$priced = $price.Invoke($null, @([decimal]1, [decimal]1000000, [decimal]0, [decimal]30, $correlation))
Assert-True ($priced.Net -eq [decimal]1000000) 'Maximum unit price remains valid'
foreach ($invalidPrice in @($null, [decimal]1000000.0001)) {
    try {
        $price.Invoke($null, @([decimal]1, $invalidPrice, [decimal]0, [decimal]30, $correlation)) | Out-Null
        throw 'Invalid Unit Price was accepted.'
    } catch {
        Assert-True ($_.Exception.InnerException.Message -match 'CRM008.*price') 'Invalid Unit Price error'
    }
}

$classify = Get-Method 'Common.CrmExeption' 'FromApiFailure'
$original = [Guid]::NewGuid()
$business = "CRM012: Approval is required.$([char]10)Correlation ID: $original"
$appError = New-Object Microsoft.Xrm.Sdk.InvalidPluginExecutionException($business)
$mapped = $classify.Invoke($null, @($appError, $correlation, $null, 'Safe fallback'))
Assert-True ($mapped.Message -eq $business) 'Direct business fault and correlation'

$fault = New-Object Microsoft.Xrm.Sdk.OrganizationServiceFault
$fault.InnerFault = New-Object Microsoft.Xrm.Sdk.OrganizationServiceFault
$fault.InnerFault.Message = $business
$wrapped = [System.ServiceModel.FaultException[Microsoft.Xrm.Sdk.OrganizationServiceFault]]::new($fault)
$mapped = $classify.Invoke($null, @($wrapped, $correlation, $null, 'Safe fallback'))
Assert-True ($mapped.Message -eq $business) 'Nested business fault and original correlation'

$fault.InnerFault.Message = 'Untrusted SDK details'
$fault.InnerFault.ErrorCode = -2147088254
$mapped = $classify.Invoke($null, @($wrapped, $correlation, $null, 'Safe fallback'))
Assert-True ($mapped.Message -match 'CRM021' -and $mapped.Message.Contains($correlation.ToString())) 'Nested stale-version fault'
$fault.InnerFault.ErrorCode = -1
$mapped = $classify.Invoke($null, @($wrapped, $correlation, $null, 'Safe fallback'))
Assert-True ($mapped.Message -match 'CRM006: Safe fallback' -and $mapped.Message -notmatch 'Untrusted SDK details') 'Unexpected SDK fault is sanitized'

'Server regression checks passed for Budget, pricing, qualification field scopes and Action fault mapping.'
