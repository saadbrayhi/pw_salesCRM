# Client web resources

## Existing JavaScript resource

Update the existing Dataverse resource named `cr39e_vn_commands` with `vn_commands.js`.
The six M3 handlers call EXT10, EXT11 and EXT12 as the signed-in user.

| Handler | Form context |
| --- | --- |
| `VN.Commands.qualify` | Lead main form, pass PrimaryControl |
| `VN.Commands.advance`, `VN.Commands.won`, `VN.Commands.lost` | Opportunity main form, pass PrimaryControl |
| `VN.Commands.addLine` | Opportunity main form, pass PrimaryControl |
| `VN.Commands.removeLine` | Opportunity form, pass PrimaryControl. A subgrid binding can also pass SelectedControlSelectedItemIds. |
| `VN.Commands.submitApproval`, `VN.Commands.cancelApproval` | Unavailable until M5 |

SolCSales 1.0.0.17 includes Advance, Won, Lost, Add Line and Remove Line.
Verify the Lead form Qualify binding in the target app and add it if missing. Set Lost to pass
PrimaryControl and correct the case of the existing Cancel Approval handler.
Keep Loss Reason on the Opportunity form so Lost gets its choice labels from
Dataverse. Keep the native Opportunity Save available for readiness fields.

## Input web resource

Reuse the exported `vn_vn_m3_command_input` HTML web resource. Its source is
`vn_m3_command_input.html`. The command resource opens it through `navigateTo`. Users
apply the inputs, close the modal, then confirm the command. The form opens
native lookup dialogs for authorized Accounts, Contacts, Products and Lines.
The modal uses per-dialog browser session storage to return inputs and the
form command clears them when the dialog closes. The same browser session
keeps an uncertain Add's Line GUID until readback or a confirmed retry.

Run `node --check src/client/webresources/vn_commands.js` and
`node --test src/client/webresources/vn_commands.test.js` for local validation. See the [M3 technical review](../../../docs/m3-technical-review.md)
for the registration, deployment and runtime test checklist.
