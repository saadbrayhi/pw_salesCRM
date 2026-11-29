# Client web resources

## `vn_commands.js`

This JavaScript web resource defines the global `VN.Commands` namespace for
model-driven Power Apps command-bar actions. The functions currently included
are:

| Function | Intended action | Current behavior |
| --- | --- | --- |
| `VN.Commands.qualify` | Qualify a lead | Shows an unavailable message; planned for M3 |
| `VN.Commands.advance` | Advance an opportunity | Shows an unavailable message; planned for M3 |
| `VN.Commands.won` | Mark an opportunity won | Shows an unavailable message; planned for M3 |
| `VN.Commands.lost` | Mark an opportunity lost | Shows an unavailable message; planned for M3 |
| `VN.Commands.addLine` | Add an opportunity line | Shows an unavailable message; planned for M3 |
| `VN.Commands.removeLine` | Remove an opportunity line | Shows an unavailable message; planned for M3 |
| `VN.Commands.submitApproval` | Submit an approval | Shows an unavailable message; planned for M5 |
| `VN.Commands.cancelApproval` | Cancel an approval | Shows an unavailable message; planned for M5 |

Each handler delegates to `VN.Commands.unavailable`, which displays a native
Power Apps alert using `Xrm.Navigation.openAlertDialog`. The current functions
do not read or update Dataverse records, and receiving `primaryControl` does
not yet imply that it is used.

## Adding it to a solution

Add `vn_commands.js` as a JavaScript web resource in the development solution,
then configure command-bar actions to use the matching function name (for
example, `VN.Commands.qualify`). Configure the action to pass the primary
control/context when needed by the eventual handler. Export and review solution
changes according to [`solutions/README.md`](../../../solutions/README.md).

Check JavaScript syntax locally with:

```bash
node --check src/client/webresources/vn_commands.js
```

## Implementation and security notes

The command handlers are client-side entry points, not a security boundary.
Future behavior should call server-side Custom APIs or plug-ins that validate
authorization, record state, and business rules. Do not rely on hidden buttons
or client-side checks to protect Dataverse operations. No such server-side
handlers are implemented yet.
