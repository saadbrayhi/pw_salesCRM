# M3 technical review

## Evidence and scope

The source review used BRD/SRS v1.4.2 and the full Curriculum and Roadmap. The static configuration review used the unmanaged SolCSales 1.0.0.16 archive at [solutions/export/SolCSales_1_0_0_16.zip](../solutions/export/SolCSales_1_0_0_16.zip). Configuration findings refer to the export. Environment configuration, registrations and integration scenarios still need live evidence.

The .NET Framework 4.8 Release build passed at baseline and after the approved corrections, EXT11, EXT12 and PL03. The client passed JavaScript syntax checks and a local Xrm mock exercise of the six command paths, M5 buttons and uncertain Add readback. The local checks establish compilation and request construction. The integration checklist covers execution in Dataverse.

## Audit remediation

| Finding | Source correction | Acceptance evidence still required |
| --- | --- | --- |
| SR03 and EXT03–EXT04 | SalesGuard checks both the initiating and executing identities before an ordinary Opportunity update. The existing checks recognize authorized EXT10–EXT12 writes before the ordinary path. | Confirm effective technical IDs and caller configuration. Prove ordinary sales-role saves and authorized nested writes still work, and unscoped technical writes are denied. |
| EXT03 and §7.1 | EXT10 has separate field allowlists for Opportunity Create, Lead completion and BPF Create. The scope still verifies the parent, effective writer, message, correlation and exact values. A Lead dispatch can use a subset of its authorized fields for native split state/status processing. | Verify the complete and split payloads, including the system behavior of the real nested Create and Update steps. |
| DM06 | The ordinary Opportunity save rejects a negative submitted Budget. Omitted, null and zero remain valid. | Set the existing vn_opportunity.vn_budget Money minimum to zero and preserve nullable metadata. Review any historical negatives before applying that configuration and verify form, direct API and supported bulk saves. |
| BR06, BR18 and UX07 | Qualify and Remove preserve definitive rejections and their correlations. After an interrupted Qualify response the client reports a saved qualification only after reading the related records and verifying reciprocal links. Remove reports whether the exact Line is visible and leaves the request outcome unconfirmed. | Exercise definitive faults, dropped responses, changed access, stale tokens and verified successful results in the actual app. |
| §6.3 and §§7.1–7.3 | EXT10–EXT12 use one error mapper. It preserves recognized CRM faults and original correlations, translates concurrency mismatches to CRM021, and sanitizes unexpected faults. All unsuccessful writes still exit by throwing. | Capture real nested fault envelopes, readable errors, correlations and rollback after intermediate writes. |

CrmConfiguration is the authoritative location for policy definitions. The unused integer reader and duplicate definitions were removed. Pricing validates the Product price once per calculation. PL01 still validates the catalog independently, and the Line command retains its access, currency and active Product checks. RiskRules and the SDK project references remain available.

The post-remediation Release rebuild passed. The Strong Name Utility confirmed public key token 10dd165875ed87b4, which matches the exported assembly. The JavaScript syntax check and all 10 local Xrm mock cases in `src/client/webresources/vn_commands.test.js` passed. The server regression suite passed all 20 cases covering Budget, EXT10 field scopes, pricing and Action fault mapping. After the Release build, run it with `powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File src/server/vn-crm.s/Test-M3Remediation.ps1`. This sets the policy for the test process only.

Dataverse acceptance remains open. Reconcile the three bound Custom APIs, PL03 steps, three PL02 images, alternate write routes, technical identity and BPF access, the Budget metadata, and the command bindings before running the live checklist.

## Export review

| Area | Observed in 1.0.0.16 | Required review |
| --- | --- | --- |
| Solution | Unmanaged SolCSales, publisher prefix vn, one model-driven app. | Retain the existing solution and reuse its components. Inspect environment-level components already deployed before adding registration changes. |
| Data | Five custom business tables with the expected ownership. Line and Request lookups to Opportunity and the Line lookup to Product use Restrict on delete and NoCascade for Assign. Opportunity has the Stage, Decision-Maker, totals, current approval, command sequence and close fields. Product unit price is Money(4) with a maximum of 1,000,000. Line Quantity and Discount are Decimal(3) and Decimal(2). | Confirm the effective currency code, precision, protected-field form settings, date behaviors and auditing. The exported Opportunity Budget permits negative money. Set its metadata minimum to zero under DM06 and keep the column nullable. The source enforces the lower bound on ordinary Budget submissions. |
| Keys | Originating Lead, Product SKU and native Task automation key definitions. | Verify that each index is Active. Confirm Opportunity optimistic concurrency and required origin on all authorized creates. |
| Process | Active workflow vn_opportunitysalesprocess with Qualify, Develop, Propose, Close and a separate org-owned instance table. The parent lookup is bpf_vn_opportunityid. | Retain this process. Check the generated stage/path metadata, caller read-only BPF privileges, writer access and exactly-one instance behavior. |
| App | All 13 named BRD views are represented, with four chart definitions and two six-control dashboards. The export also includes platform and additional saved views. No New commands are available on the inspected Opportunity locations and the Line form Save is hidden. | Verify app-visible view inventory, actual filters, chart bindings, dashboard references and representative/manager access. Confirm closed forms and BPF controls against UX02 and UX05–UX11. |
| Activities | Lead and Opportunity have related activities enabled. The export includes Task's automation key and its native form. | Verify concrete Regarding targets, native Phone Call form, From/To party targets, table-specific status mappings and audit at the environment. PL03 accepts resolved User, Account and Contact parties. Unresolved prospect handling requires verified target metadata. |
| Plug-ins | Signed sandbox assembly with the QualifyLead plug-in type, PL01 and PL02. There are 30 synchronous PreOperation steps, comprising nine PL01 steps and 21 PL02 steps. | Reuse the assembly and supported existing steps. The export omits Custom API definitions and PL03 steps. Three existing PL02 steps need pre-images for the new nested writes. |
| Command bar | Existing Advance, Won, Lost, Submit Approval and Cancel Approval actions use cr39e_vn_commands. Lost has no JavaScript parameter. Cancel Approval is bound to lowercase cancelapproval. | Reuse those actions and correct their bindings. Qualify, Add Line and Remove Line are absent as implemented command records in this export. |
| Identities and policy | Three business roles, an internal writer role and an integrity reader role. Policy defaults are 50,000, 10, 30, 14 and 7. Identity definitions are present for the reader, writer, roles and sales BUs, with ID casing variations. | Confirm effective identities, role privileges and environment variable schema casing. The export lacks vn_AutomationWorkerId. Provision a distinct, authorized principal and populate the configuration before API and PL03 testing. |

## Implementation and requirements matrix

“Source” means code exists and was reviewed locally. The PRT, solution and runtime checks below are still outstanding.

| BRD | Source and configuration disposition |
| --- | --- |
| BR01 | Existing Lead capture guard checks required fields, contactability, base currency and Active/New defaults. Exercise the native and direct paths. |
| BR02 | Existing Lead Update guard permits eligible Contacted with Next Step and follow-up. Verify the native status UI and legacy route behavior. |
| BR03 | Existing EXT10 creates one deal and closes an eligible Lead under the synchronous contract. Confirm registration and rollback. |
| BR04 | EXT10 and the Qualify command use the three optional-GUID combinations and active matching customer lookup filters. |
| BR05 | Existing EXT10 retains reused customer fields and owner and writes Primary Contact on a newly created Account. |
| BR06 | Existing EXT10 uses the unique-origin key and stored Lead results. Client qualification can read back saved links after an interrupted response. |
| BR07 | Existing SalesGuard handles supported disqualification reasons, Duplicate references, trimmed comments and terminal protection. |
| BR08 | Existing PL01 guards Contact parent, Account Primary Contact and customer deactivation while used by an active Opportunity. Its alternate-route registrations require review. |
| BR09 | Existing native customer configuration and PL01 cover contactability and preferred method. Downstream draft enforcement belongs to M6. |
| BR10 | Existing EXT10 is the protected Opportunity creation route and initializes Qualify/10%, totals, correlation, source and owner. Existing PL02 denies raw Create. Confirm zero values and exactly one BPF. |
| BR11 | EXT11 supports adjacent Advance, validates the existing active process path and updates its stage and traversed path in the same transaction. |
| BR12 | EXT11 reads persisted Need, Decision-Maker, active matching customer and Next Step, then checks priced scope, proposal summary and Expected Close Date as stages require. Existing PL02 guards ordinary Open field clears. |
| BR13 | EXT11 derives Probability through OpportunityRules for Open stages and saves Won 100 and Lost 0. |
| BR14 | Existing catalog rules and Product metadata govern SKU, state, base currency and price. EXT12 stores immutable name, SKU and price snapshots. The approved price-cap correction also verifies the limit in the shared rule. |
| BR15 | EXT12 checks the caller, parent, active Product, Add GUID and pricing inputs before the protected Line insert. |
| BR16 | EXT12 removes only an authorized Line of the Open bound Opportunity. A new Add is a separately confirmed command. |
| BR17 | EXT12 uses PricingService rounding and recalculates saved Net and maximum discount. The integrity reader pages the saved Line set by bound parent. |
| BR18 | EXT12 uses EXT02 before child writes. Line, totals, progress and approval changes all run in the root synchronous transaction. |
| BR19 | Actual Add/Remove supersedes the current Pending/Approved Request. A Rejected result retains its history and its pointer is cleared. Failed and absent/duplicate attempts do not represent a Line change. |
| BR20 | EXT11 checks approval thresholds against verified saved money and discounts. EXT12 governs pointer invalidation. Submit and native Manager resolution for Submit remain M5. |
| BR21 | PL02 protects Request and pointer writes. EXT11 checks current Approved result, saved owner, responder, Manager role/BU and matching financial snapshots for Won. Verified RecordDecision and Cancel remain M5. |
| BR22 | EXT11 requires Open/Close, positive priced scope, comments and an inclusive Created On to UTC Today date. It freezes Total as Closed Amount and requires valid approval where triggered. |
| BR23 | EXT11 allows Lost from any Open stage with an approved reason, comments and a valid actual date. It keeps proposed Total and saves zero Closed Amount. |
| BR24 | PL02 protects terminal commercial fields. PL03 uses native activity records and makes no parent writes. The existing business stage is retained on Won/Lost. |
| BR25 | Mandatory ownership protections remain. Selective transfer is advanced. |
| BR26 | PL03 validates concrete Task/Phone Call Regarding, the actual caller's access and resolved native From/To parties. |
| BR27 | PL03 checks the installed table's status metadata and date ordering, and denies terminal edits, reopening and deletion. Native commands own actual-date defaults. |
| BR28 | The existing key definition is reused. PL03 rejects business attempts to author the key and keeps existing keys immutable. WF01 generated creation and WF00/WF02 processing remain M5. |
| BR29 | Actual Advance, closure and Line changes set Last Progress On. Existing PL02 applies ordinary Opportunity progress logic. Native activity operations leave commercial progress unchanged. |
| BR30 | Existing server risk helper remains available for its later consumers. Risk display and reporting acceptance are outside M3. |
| BR31 | Existing model-driven inventory was reviewed from the export. The M3 form commands are implemented in source. Code app, agents, cloud flows and Power BI remain assigned to their respective milestones. |

| Cross-cutting references | Disposition |
| --- | --- |
| DM01–DM07, DM09 | Reused exact exported table/column metadata and the BPF relationship. See currency, Budget minimum and key readiness in the export review. |
| DM12–DM14, UX08 | Reused native Task, Phone Call and ActivityPointer. Confirm actual Regarding, parties, audit and alternate-message coverage. |
| UX02, UX05, UX07, UX09, UX11 and EXT05–EXT09 | Six handlers, native lookups and confirmations, typed Actions, ETags, stable Line GUID and readback. Command configuration and visibility require publication and review. |
| SR01–SR05, EXT01–EXT04 | Existing roles, shared domain services, caller authorization and conflict coordinator are reused. Guards match the synchronous recognized root, bound parent, correlation, caller, permitted child/table/message, technical writer and exact payload. The internal writer serves the BPF and protected Request updates. |
| PL01 and PL02 | Existing source and exported registrations were reviewed. New protected handling applies only to the nested M3 paths. The approved technical identity changes exclude technical principals from root sales commands and keep the integrity reader separate. |
| PL03 and §8.4 | Native guard is compiled. Registration, actual status/participant scenarios, contention and rollback remain to be demonstrated. |
| §§7.0–7.5 | EXT10–EXT12 are the three M3 Action implementations. EXT13 remains the fourth family in the design for M5. |

## PRT and API configuration

1. Update the existing signed sandbox assembly from the validated Release artifact using the same private signing key. Keep the documented PL01 and PL02 steps. Confirm they are enabled, synchronous stage 20, and attributed to the actual execution user for guarded nested operations. Verify the assembly identity against the exported assembly before updating it.
2. Add a PreImage on PL02-UpdateBPF with bpf_vn_opportunityid. Add a PreImage on PL02-DeleteLine with vn_opportunity, and on PL02-UpdateRequest with vn_opportunity and vn_result. Use Target as the image message property where the platform supports it. Keep the existing Lead, Opportunity and master-data pre-images. The new guards fail closed if the required images are unavailable.
3. Register NativeActivityGuard for Task and PhoneCall Create, Update and Delete, plus Assign and the supported legacy state routes. Use synchronous PreOperation with broad Update coverage. The activity guard reads the caller-visible saved record, so it does not depend on a pre-image. For base ActivityPointer, register supported write paths that independently reach Task/Phone Call rows and confirm concrete native saves still pass. Add the global Associate/Disassociate checks for native Regarding/party links.
4. Verify supported PL01 alternate routes for Associate/Disassociate, Merge and SetState. Verify PL02 legacy state and supported alternate/bulk paths on Lead, Opportunity, Line, Request and the generated BPF instance. Single-row Create and Update guards ordinarily participate in matching bulk pipelines for standard tables. Confirm that behavior for each relevant table and add a dedicated supported guard step only where coverage is missing. Verify signed-in roles lack bypass privileges and review activity/party Restore or other enabled features where the actual environment exposes those events.
5. Inspect existing Custom APIs in the environment before adding definitions from the table below. Use Entity binding, Action, public metadata, AllowedCustomProcessingStepType None, the specified stage-30 plug-in type and a real bound-table Read execute privilege. The export uses prvReadvn_Lead and prvReadvn_Opportunity. Mark each API, request parameter and response property non-customizable in managed release definitions. Dataverse generates Target.

| Action | Binding and main plug-in | Explicit request parameters | Typed response properties |
| --- | --- | --- | --- |
| vn_QualifyLead | vn_lead, QualifyLead | OpportunityName String and ExpectedCloseDate DateTime required. ExpectedRowVersion String required for first attempt. ExistingAccountId Guid and ExistingContactId Guid conditional. | AccountId Guid, ContactId Guid, OpportunityId Guid, WasAlreadyQualified Boolean, CorrelationId String |
| vn_TransitionOpportunity | vn_opportunity, TransitionOpportunity | Command String and ExpectedRowVersion String required. TargetStage Integer optional for Advance. Comments String and ActualCloseDate DateTime required for Won/Lost. LossReason Integer required for Lost. | Stage Integer, StatusReason Integer, CommandSequence Integer, CorrelationId String |
| vn_EditOpportunityLine | vn_opportunity, EditOpportunityLine | Operation String, ExpectedRowVersion String and LineId Guid required. ProductId Guid, Quantity Decimal and DiscountPercent Decimal required for Add. | LineId Guid, Total Decimal, WasAlreadyApplied Boolean, CorrelationId String |

Set branch-specific request parameters optional in API metadata and verify the generated Action metadata and JSON types. EXT12 uses a safe conflict for a duplicate Add or an absent Remove. Its successful mutation responses therefore report WasAlreadyApplied as false. The client uses actual exact-ID readback to resolve an uncertain Add.

Microsoft documents the [Custom API configuration contract](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/custom-api), [plug-in impersonation](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/impersonate-a-user), [optimistic concurrency](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optimistic-concurrency), [BPF SDK operations](https://learn.microsoft.com/en-us/power-automate/developer/business-process-flows-code), [split state/status updates](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/special-update-operation-behavior) and [bulk pipelines](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bulk-operations).

## Solution and environment follow-up

- Keep the Lead, Opportunity, Product, Line, Request, Account, Contact, native activities and existing BPF. Update the existing cr39e_vn_commands JavaScript resource and publish the one new Input HTML web resource as vn_/m3-command-input.html. Reuse the existing Advance, Won, Lost and M5 command records. Add only the missing Qualify, Add Line and Remove Line bindings. Configure their form and optional grid arguments as described in the [web resource notes](../src/client/webresources/README.md).
- Keep Opportunity Save available for ordinary fields, including Decision-Maker. Check the Lead/Opportunity/Line/Request closed and read-only form behavior, the Loss Reason field on the Opportunity form, the existing Line subgrid and native Next/Back denial. Keep approval commands unavailable until M5.
- Resolve and validate the deployed root role, sales BU, technical identity and policy environment variables. Use the actual definitions and deliberately scoped values. Preserve distinct business callers, internal writer, reader and Worker. Check the effective roles for config reads, business-row and related Append/Append To rights, disabled-user denial, and any inherited system privileges.
- The exported writer role grants the intended BPF and Request write permissions and omits explicit Workflow/ProcessStage read privileges. Verify the writer's effective access to the process definition, active path, stage and user state. Supply only the missing read rights required by those calls. The exported integrity reader includes unrelated SharePoint and plug-in metadata privileges. Review its effective role and narrow it to the required integrity reads during the later environment review.
- Confirm the originating, Product SKU and Task key indexes report Active, and inspect the custom Opportunity optimistic concurrency property. Verify base currency, due-date handling, table/column audit and restrict-delete/non-cascade settings. Record the actual base-currency code in the project README after environment verification.
- Export the reviewed solution and inspect the updated Custom API, step, image and command definitions after registration. The baseline archive is retained as evidence.

## Integration testing checklist

For each test, keep the source and solution versions, persona/BU, inputs, expected and persisted values, response, and correlation or trace. Reread using a new request after a failure. Exercise both the model-driven app and the supported SDK/Web API paths under the real identities.

### Registration and identities

- [ ] Inspect the 30 baseline steps and the new steps and images. Confirm the three bound Actions match the generated metadata, exact inputs and outputs, main-operation plug-in type, execute privilege and synchronous transaction.
- [ ] Prove initiating caller attribution across the parent compare-and-bump, same-identity regular child writes and distinct writer BPF/Request operations. Confirm the reader observes transaction-consistent bounded Line reads.
- [ ] Test Rep A1's own rows, denial against Rep A2's private deals and Rep B1's known GUIDs, Manager A's authorized Sales A scope and Sales B denial, and ordinary Sales Administrator access. Verify organization customer Read with protected cross-owner Writes.
- [ ] Verify the Worker, reader and writer cannot execute root sales commands. Confirm unscoped writer Opportunity, BPF and Request edits and raw Worker Request PATCH are denied. Confirm ordinary Rep/Manager saves and authorized nested writes still work. Missing, disabled, mixed-up or mismatched technical identities should fail before protected writes commit.
- [ ] Inspect privilege inheritance, app-open grants, denied direct Share/Assign, bypass rights, auditing and support-safe correlation. Cross-BU failures must avoid disclosing protected record details.

### Lead and customer

- [ ] Capture a valid Lead with defaults, mark Contacted with the saved readiness fields, then qualify from each of the three explicit customer paths. Verify owner retention, customer preservation, proper Account Primary Contact behavior, origin key, protected result links and exactly one Qualify BPF.
- [ ] Deny Contact without Account, empty or inaccessible GUID, wrong Account membership, inactive customer, stale Lead token, unauthorized ownership/linking, incomplete assessment and negative Budget. Test simultaneous qualification and a fault after intermediate writes. Inspect absence of duplicate deals, extra customer rows and orphaned BPFs.
- [ ] Test an already-qualified readback, permitted Disqualified reasons and Duplicate reference checks. Verify terminal Lead fields and master-data integrity across native save, direct API, supported Assign/state and bulk paths.

### Advance and close

- [ ] Save Decision-Maker and advance through all three adjacent transitions. Verify Probability 30/60/90, Stage Entered On, Last Progress On, exactly one BPF and the active stage/path after each commit.
- [ ] Deny forward skips, Back, missing persisted prerequisites, missing positive Lines or Total at Propose/Close, mismatched customers, direct stage/Probability/status edits, native Next/Back and raw BPF writes. Test protected ordinary readiness fields after progression.
- [ ] Win a non-triggering Close Opportunity with positive Lines, valid date and comments. Verify Inactive/Won, Probability 100, frozen Closed Amount equal to Total, unchanged business stage and preserved Lines.
- [ ] Lose a separate Open Opportunity earlier in the pipeline. Verify Inactive/Lost, Probability 0, Closed Amount zero, preserved proposed Total and valid reason. Test Other, blank/whitespace comments, lost reason absent/invalid and dates on both inclusive boundaries and outside the range.
- [ ] Block Won from the wrong stage, with empty/zero scope, and at Total = 50,000 or a Line discount above 10% without genuine current approval. Confirm a 10% discount alone and Total below 50,000 do not trigger approval.
- [ ] Force an approved test-environment fault at BPF Update or after the parent latch. Confirm the sequence, stage, fields, and path roll back together. Race duplicate Advance, Line/Won and the ordinary save paths near closure.

### Line pricing, retries and approval protection

- [ ] Add an active base-currency Product. Verify caller rights, inherited parent owner/BU, unchanged snapshots after Product changes, and Quantity, Gross, Discount Amount and Net. Check 3 × 100.0050 with 10% produces 300.02, 30.00 and 270.02. Remove the last Line and verify zero Total and MaxDiscount.
- [ ] Reject foreign currency, invalid/inactive Product, quantity and discount boundaries and excess precision, negative inputs and aggregate overflow above 1,000,000,000. Verify a failed Add after a committed Remove preserves the reduced proposal.
- [ ] Reuse the same Add GUID under the same and a different parent, including concurrent requests. Use exact-ID readback after an interrupted response and verify one Line at most. Remove absent or mismatched Lines without a second money event.
- [ ] Test simultaneous Add/Add, Add/Remove and a stale read after another device changes the parent. Confirm no orphan, partial Line set or incorrect aggregate after forced faults following the latch, mutation, totals or Request updates.
- [ ] Verify direct Line CRUD/Assign and supported alternate/bulk routes, parent financial/approval pointer mutations, raw Approval Request result changes and closed Opportunity commercial writes are denied. Include equivalent requests under configured technical identities.
- [ ] When genuine records are available through M5, prove actual Add/Remove supersedes Pending and Approved, preserves Rejected history while clearing its pointer, and a same-total Remove/Add sequence does not revive approval. Also prove rollback retains the prior current pointer and Request on failed mutation.
- [ ] During M5 acceptance, verify genuine current Manager approval and permitted approval-required Won. Deny missing, stale, mismatched, Pending, Rejected, Cancelled and Superseded Requests and unverified respondents. Use genuine decisions from the authorized workflow for these tests.

### Native work and app commands

- [ ] Create Task and Phone Call against authorized Lead/Opportunity and applicable Account/Contact records. Verify real Regarding metadata and native User/Account/Contact party lists. Deny unsupported or wrong-BU targets, custom Lead as a resolved participant, bad party masks, missing participants, missing Scheduled End and reversed date ranges.
- [ ] Check independent open status changes, completion and cancellation for both tables using the actual table-specific reasons and native actual dates. Deny reopen, edit, Assign, deletion and supported alternate/base-table routes for completed or cancelled history.
- [ ] Confirm manual Task creation leaves the key null, arbitrary writes and resets are refused, and permitted editing of an existing open generated Task preserves the key. Test authorized generated creation and active-key retries when WF01 is implemented in M5.
- [ ] Create and complete activities after Won or Lost. Compare the parent stage, state, amounts, approval pointer, command sequence and Last Progress On before and after.
- [ ] Exercise all six form commands, picker filters, explicit create confirmations, dirty-form guidance, ETag staleness, session handoff, double-clicks, interrupted Add, selection state, form and Line subgrid refresh, readable errors and correlation. Validate actual browser behavior of the dialog and ensure M5 approval commands remain unavailable.

## Previous code and remaining review points

- The older project file references several supporting packages beyond the two Dataverse SDK assemblies. Check actual assembly references and supported packaging before pruning dependencies or changing the signed assembly layout.
- The existing CRM exception class has a misspelling in its name. A rename is optional maintenance.
- Inspect PL01 alternate registration coverage and the effects of supported bulk and cascade behavior in the actual environment. The export has no PL01 alternate-route steps, and its platform-managed navigation routes remain unverified.
- Validate the transaction assumptions that compilation cannot prove, especially conditional RowVersion enforcement within the stage-30 Actions, split native state/status updates, protected pre-image availability, nested context attribution and BPF synchronization. The design treats unavailable metadata or unverified relationships as a runtime gate for the affected work.
