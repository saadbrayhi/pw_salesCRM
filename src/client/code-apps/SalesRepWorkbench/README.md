# Sales Rep Workbench

The M4 Power Apps Code App provides two screens for sales reps. **Today (CA01)** shows their due work and Opportunities that need attention. **Qualify (CA02)** reviews a saved Lead and invokes the existing transactional EXT10 action. Both screens link to the model-driven CRM for full record access.

## Architecture and identity

| Path | Responsibility |
|---|---|
| [`src/App.tsx`](src/App.tsx), [`src/lib/session.ts`](src/lib/session.ts) | Load the Power Apps session and navigate between Today and Qualify. |
| [`src/screens/`](src/screens) | Queues, record selection, form feedback and qualification results. |
| [`src/lib/queues.ts`](src/lib/queues.ts), [`src/lib/today.ts`](src/lib/today.ts) | Today queries, UTC risk evaluation, paging, and Lead follow-up save and readback. |
| [`src/lib/qualificationData.ts`](src/lib/qualificationData.ts), [`src/lib/qualify.ts`](src/lib/qualify.ts) | Customer and Lead queries, action arguments, submission guard, and verification of saved qualification links. |
| [`src/generated/`](src/generated), [`.power/schemas/`](.power/schemas) | Generated Dataverse types, services and action metadata. Regenerate through supported Power Apps tooling if the contract changes. |
| [`power.config.json`](power.config.json), [`vite.config.ts`](vite.config.ts) | Code App host configuration, build entry point and Power Apps Vite plugin. |
| [`tests/`](tests) | Node regression tests for CA01 and CA02 with local service and transport doubles. |

`getContext()` obtains the signed-in Dataverse `systemUserId` and organization URL from the Power Apps host. Generated services query Dataverse as that user. Owner filters make the queues personal, while Dataverse and the server-side CRM rules enforce access, sales scope and allowed writes. A missing session blocks the app. Record links use the current organization and the model-driven app unique name `vn_VNSCRM`.

## Local development

Use Node.js 24 and npm with Power Platform CLI and access to the configured DEV environment. Run from this directory. The repository already includes the app host and generated data-source configuration. Confirm the environment before using those references.

```powershell
npm.cmd ci
npm.cmd run dev
```

Open the **Local Play** URL printed by Vite and sign in as the relevant CRM test user. This runs the app in the Power Apps host and serves the UI from the local dev process. Use that session for Dataverse reads and writes.

```powershell
npm.cmd run lint
npx.cmd --no-install tsc -b --force
npm.cmd run build
node --test tests/today.test.mjs tests/qualify.test.mjs
```

Build compiles TypeScript and produces `dist/` with `index.html` as the configured entry point. If Windows sandbox access blocks Vite’s default configuration loader, use `npm.cmd run build -- --configLoader runner`. See the [M4 technical review](../../../../docs/m4-technical-review.md) for test evidence and publication gates.

## CA01 Today

All queues filter on the signed-in owner and active state in Dataverse. The first page and its continuations use the same UTC snapshot. Refresh or change queues to evaluate a new snapshot.

| Queue | Server filter and order | Selected columns |
|---|---|---|
| Leads | `vn_nextfollowupdate` through UTC today. Earliest follow-up first, then rating and Lead ID. | `vn_leadid`, `vn_name`, `vn_nextstep`, `vn_nextfollowupdate`, `vn_rating`, `statuscode`, `statecode` |
| Tasks | Unfinished native Tasks with `scheduledend` before tomorrow at 00:00 UTC. Earliest first, higher priority first for ties, then activity ID. | `activityid`, `subject`, `scheduledend`, `prioritycode` |
| Phone calls | Unfinished native Phone Calls with the same UTC boundary and ordering as Tasks. | `activityid`, `subject`, `scheduledend`, `prioritycode` |
| Opportunities | Open Opportunities with any BR30 signal or a close date through the seventh UTC day after today, inclusive. Order by expected close, next follow-up and Opportunity ID. | `vn_opportunityid`, `vn_name`, `statecode`, `vn_expectedclosedate`, `vn_lastprogresson`, `vn_nextfollowupdate`, `vn_stage` |

BR30 flags an expected close or follow-up date before UTC today, or a last-progress timestamp more than 14 days before the snapshot instant. The screen shows every known reason and its source date. A missing fact is shown as **Data unavailable**. The seven-day closing horizon is a Workbench display decision because the BRD leaves “closing soon” unspecified. It adds upcoming closes to the queue while keeping BR30 risk criteria intact.

Requests select the displayed fields and request up to 50 rows per page. **Load more** passes the SDK’s opaque `skipToken` back with the same query and ordering. The screen distinguishes loading, authorized empty results, denied access and retryable errors. It displays the rows actually loaded.

The only inline edit is an Open Lead’s `vn_nextstep` or `vn_nextfollowupdate`. The client sends changed fields and then retrieves the saved values. Inputs stay available on rejection. If the save is accepted but the read fails, **Retry readback** issues a read only. A verified follow-up after today removes the Lead from the current queue.

## CA02 Qualify

Open a Lead from Today or search your authorized Open Leads. Assessment reads the saved Lead by owner and ID, displays its version and explains missing prerequisites. The Lead must be Active/Contacted and ready for conversion. Assessments include saved company and contact details, need, next step, follow-up and other required Lead fields. Use the model-driven form to correct saved values and refresh before proceeding.

Choose an Opportunity name, a close date on or after UTC today, and one of three paths. Active Accounts are searched as the caller. Contact search filters to active Contacts of the selected Account. Lookup paging uses the same 50-row limit and SDK continuation pattern. Changing the Account or path clears stale selections and confirmation. Every path requires explicit confirmation of the records that will be created.

| Customer path | Optional EXT10 inputs |
|---|---|
| Reuse an Account and its Contact | Supply `ExistingContactId` and `ExistingAccountId`. |
| Reuse an Account and create a Contact | Supply `ExistingAccountId` and omit `ExistingContactId`. |
| Create both Account and Contact | Omit both. |

The generated Lead-bound action takes arguments in this order:

```text
vn_QualifyLead(id, OpportunityName, ExpectedCloseDate, ExpectedRowVersion?, ExistingContactId?, ExistingAccountId?)
```

**Contact ID comes before Account ID.** The app passes `undefined` for the Contact position when supplying only an Account and omits unused trailing arguments otherwise. JSON serialization drops unused parameters. The action receives a UTC DateTimeOffset and the last-read version. The client prefers the weak ETag and can use an exact `versionnumber` string or safe integer fallback. EXT10 rechecks authorization, customer eligibility and RowVersion, then performs conversion in a single transaction. Customer and Opportunity creation happen through EXT10.

The submission guard prevents simultaneous calls and locks the current snapshot after success, a stale-version conflict, or an uncertain outcome. Rejections preserve the draft. **Check saved result** reads the Lead again before enabling an explicit retry with a fresh version and confirmation. When the Lead is already qualified, readback verifies accessible related records and their reciprocal Opportunity links. After a successful action, the assessment switches to the saved Inactive/Qualified row only when those links also match the returned Account, Contact and Opportunity IDs. A read failure leaves the action result visible and offers **Retry readback**, which performs reads only. The result includes model-driven record links and the server correlation ID when returned.

The [M4 technical review](../../../../docs/m4-technical-review.md#m3-integration-and-known-behavior) covers DEV compatibility, ownership and legacy data. Use the [solution guide](../../../../solutions/README.md#m4-packaging-and-publication) for publication prerequisites.
