# Run with Windows PowerShell after building Release.
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot 'vn-crm.s/bin/Release'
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

$budget = Get-Method 'Domain.OpportunityRules' 'ValidateBudget'
Test-Case 'Budget accepts null' { $budget.Invoke($null, @($null, $correlation)) }
Test-Case 'Budget accepts zero' { $budget.Invoke($null, @([decimal]0, $correlation)) }
Test-Case 'Budget accepts a positive amount' { $budget.Invoke($null, @([decimal]123.45, $correlation)) }
Test-Case 'Budget rejects a negative amount' {
    Assert-CrmError 'CRM008.*Budget' { $budget.Invoke($null, @([decimal]-1, $correlation)) }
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

$passed = @($results | Where-Object { $_ }).Count
$failed = $results.Count - $passed
Write-Output "Server regression results: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
