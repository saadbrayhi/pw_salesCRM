# M4 technical review and acceptance

**Evidence through December 28, 2026.** PCF01, CA01 and CA02 are implemented, and the main DEV functional journeys passed. The Workbench was published to crm.s. Hosted entitlement and launch verification and the updated solution export remain open. Full BRD/SRS §8.5 acceptance is pending.

## Requirements and evidence

| BRD/SRS §8.5 deliverable | Implementation | Verification and remaining evidence |
|---|---|---|
| PCF01, BR30 | Read-only DealHealthPanel on the Opportunity Summary. Six manifest bindings, direct record state, UTC health and visible reasons. | Published DEV model-driven host was reported showing Healthy, At Risk, Closed and Data unavailable, including the direct `statecode` binding. Prior build and 29 automated tests were reported. Retain binding and accessibility evidence in the release record. |
| CA01 Today | Signed-in rep’s due Leads, Tasks and Phone Calls plus relevant Opportunities. Server filters, selected columns, SDK paging and narrow Lead edits with readback. | Operator reported all four queues working in DEV Local Play. A Lead follow-up edit persisted in Dataverse. Moving its date beyond today removed it from the queue. Large-page, UTC boundary and denied/error paths still need retained live evidence. |
| CA02 Qualify, §7.1 | Readiness assessment, three deliberate customer paths, last-read version, generated bound EXT10 action and read-only recovery. | Rep A1 completed all three paths in DEV Local Play. The last journey showed the saved Inactive/Qualified Lead after post-action verification. Keep separately reproducible evidence for conflicts, interrupted responses and denials. |
| Hosted Workbench deliverable | [Workbench source, generated data/action metadata and host configuration](../src/client/code-apps/SalesRepWorkbench/README.md). | Local Play used the Power Apps host and a local server. The CLI confirmed publication to crm.s in SolCSales. Published app ID: `6dd7ee48-ecdf-46f3-8643-1057233414cd`. Standalone launch, entitlement checks and retained authorized/denied Rep A/B journeys remain pending. |

### Automated verification

| Run | Results | Evidence |
|---|---|---|
| Workbench, December 28, 2026 | CA01 **14/14**, CA02 **26/26**, total **40/40**, zero failures. ESLint and production build passed with the normal Vite loader. | Operator ran `npm.cmd run lint`, `npm.cmd run build` and both Workbench test files. Reported build time was 3.11 seconds. |
| PCF01, previous run | **29/29** and build passed. | Previously reported. |
| Standard server Release, previous run | **244/244**. | Previously reported. |
| DEV compatibility server Release, previous run | **247/247**. | Previously reported. |
| Model-driven client commands, previous run | **17/17**. | Previously reported. |

The documentation review also reran both Workbench Node suites and observed **40/40** passing. The suites exercise query construction, UTC boundaries, token paging, narrow edits, first-attempt version checks, the action parameter order, double-submit prevention, and qualification readback. Test doubles do not establish Dataverse privileges, server transaction outcomes or browser behavior in the hosted app.

### Operator-reported DEV qualification

| Customer path, Rep A1 | Correlation ID |
|---|---|
| Create Account and Contact | `a09d3bb4-4a7f-4cb7-9655-90dd9a34bffd` |
| Reuse Account and Contact | `3dcedcf9-ecaf-4603-b081-22fb30ad4fa9` |
| Reuse Account and create Contact | `73631272-7b40-4c73-b50d-2b90ce83886e` |

The last journey displayed the persisted Inactive/Qualified assessment and the returned Account, Contact and Opportunity IDs after the readback fix. The operator also confirmed security-role behavior. Individual Rep B artifacts, a complete allowed/denied role matrix and negative-case traces were not supplied for this review.

## PCF01 DealHealthPanel

The virtual control `VN.DealHealthPanel` version `0.0.2` uses host-provided React and Fluent UI libraries. See the [manifest](../src/client/pcf/DealHealthPanel/DealHealthPanel/ControlManifest.Input.xml) and [input mapping](../src/client/pcf/DealHealthPanel/DealHealthPanel/pcfInput.ts). Configure these bindings on the Opportunity Summary:

| Manifest input | Opportunity column | Manifest type |
|---|---|---|
| `lastProgressOn` | `vn_lastprogresson` | `DateAndTime.DateAndTime` |
| `expectedCloseDate` | `vn_expectedclosedate` | `DateAndTime.DateOnly` |
| `nextFollowupDate` | `vn_nextfollowupdate` | `DateAndTime.DateOnly` |
| `stage` | `vn_stage` | `OptionSet` |
| `stateCode` | `statecode` | `OptionSet` |
| `nextStep` | `vn_nextstep` | `SingleLine.Text` |

The control reads the form’s bound values. `getOutputs()` returns an empty object. Date Only inputs preserve the calendar date supplied by the form, and Last Progress remains an instant. `statecode = 1` displays **Closed** with no active risk. On an Open row, BR30 flags dates before UTC today and last progress strictly older than 14 days. Missing required facts display **Data unavailable** and retain any known risk reasons. With complete facts, at least one reason shows **At Risk** and no reasons shows **Healthy**. Stage and Next Step provide context.

[The control](../src/client/pcf/DealHealthPanel/DealHealthPanel/index.ts) updates from host bindings and [a 60-second clock](../src/client/pcf/DealHealthPanel/DealHealthPanel/minuteClock.ts). The React view unsubscribes on unmount. `destroy()` clears the timer and listeners. The named and keyboard-focusable panel uses a visible focus indicator, text status labels, a polite live region, and responsive layouts with source dates. It uses the host’s CRM theme when available.

Build and test from [the PCF project](../src/client/pcf/DealHealthPanel):

```powershell
cd src/client/pcf/DealHealthPanel
npm.cmd ci
npm.cmd run build
node --test tests/dealHealth.test.cjs tests/pcfIntegration.test.cjs
```

For packaging, include the built control in the reviewed Dataverse solution, confirm the six bindings in the target Opportunity form and publish that form and app. The [solution guide](../solutions/README.md#m4-packaging-and-publication) describes the release workflow. The checked-in export is older than the reported DEV binding, so inspect the next export for the component and form binding.

## M3 integration and known behavior

- **Lead save returned CRM005.** Dataverse supplied `timezoneruleversionnumber` on an ordinary date update. [SalesGuard](../src/server/vn-crm.s/vn-crm.s/Plugins/SalesGuard.cs) now permits a valid `Int32` echo of `-1` or higher only on the supported ordinary Open Lead date path with `vn_nextfollowupdate` or `vn_buyingtargetdate`. It removes the metadata before persistence. The Lead validation still requires Next Follow-up on Open Leads. Buying Target Date can be cleared. Closed, protected and unsupported writes retain their guards.
- **CRM018 is an ownership restriction.** [EXT10](../src/server/vn-crm.s/vn-crm.s/Custom-Api/QualifyLead.cs) requires an enabled individual Lead owner with an eligible sales role, in the matching configured Sales A or Sales B business unit. A System Administrator-owned Lead outside authorized sales scope can fail even when the record is readable. Validate under a permitted rep and an eligible owned Lead. Troubleshooting does not require expanding roles or changing the rule.
- **Legacy Lead data requires correction.** Older records can contain Active `statecode = 0` with generic Active `statuscode = 1`. [LeadRules](../src/server/vn-crm.s/vn-crm.s/Domain/LeadRules.cs) and SalesGuard allow an explicit authorized correction to Active/New under normal required-field checks. After a valid Contacted transition, refresh the saved assessment. Invalid readiness fields and inconsistent links can also prevent qualification. Use normal CRM validation and authorized pathways to correct the source data.
- **Qualification succeeded but the assessment was stale.** [The Qualify screen](../src/client/code-apps/SalesRepWorkbench/src/screens/Qualify.tsx) now rereads the Lead and its accessible Account, Contact and Opportunity, validates reciprocal links and compares their IDs to the action result before replacing the assessment. A readback failure retains the result and offers a read-only retry. An uncertain action response first requires a fresh saved-record check. Saved links alone cannot attribute creation to a particular invocation.

### Standard contract and temporary DEV GUID behavior

Under §7.1, an unused `ExistingAccountId` or `ExistingContactId` is omitted. Standard Release rejects an explicit empty GUID. Previously observed DEV binding delivered `Guid.Empty` to the plug-in for omitted and explicit-null GUID values. The opt-in `EnableExt10DevGuidCompatibility=true` build treats this value as absent for the two optional customer IDs only. An explicit empty GUID is indistinguishable at that boundary. Invalid types and Contact-only requests remain rejected. The Workbench continues to omit unused IDs and sends neither null nor empty GUIDs as placeholders. Confirm the target assembly variant and record the approved resolution for the DEV deviation before accepting the standard release contract. See the [M3 technical review](m3-technical-review.md#temporary-dev-deviation-from-brd-71).

## Closure checklist

- [x] Publish the hosted Workbench in crm.s and record its app ID.
- [ ] Verify hosted launch after stopping the local dev server.
- [ ] Verify app sharing, required entitlements and Dataverse access under Rep A and Rep B. Record allowed and denied journeys, including cross-BU access and unauthorized qualification.
- [ ] Capture real-host date, accessible error and keyboard evidence. Retain PCF binding and responsive layout checks. Validate Workbench queue and picker continuations at more than 50 matches and exercise UTC boundaries in the host.
- [ ] Exercise stale version, already-qualified, interrupted action, denied readback and rollback with approved fixtures. Confirm at most one Opportunity per Lead and check that readback retries do not issue another action.
- [ ] Capture the reviewed M4 solution export, including PCF control and form binding plus the published app or the agreed ALM reference. Verify dependence on the deployed M3 assembly and Custom API registrations. Review the versioned artifacts and complete the final repository commit.
