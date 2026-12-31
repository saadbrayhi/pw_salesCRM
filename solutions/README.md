# Power Platform solutions

Power Platform components are configured in the development environment and
captured in solution exports for review, backup, and deployment. Keep solution
artifacts here; do not use temporary scripts or direct metadata dumps as a
substitute for a solution export.

The current repository snapshot is [SolCSales 1.0.0.19](export/SolCSales_1_0_0_19.zip), an unmanaged export. It contains the model-driven CRM and EXT10–EXT12 registrations. The archive does not contain the M4 DealHealthPanel or published Workbench. Keep it as a historical reference until an updated export is reviewed.

## Recommended workflow

1. Make and validate changes in the designated development environment.
2. Export the solution as **unmanaged** for development/source control.
3. Unpack the export with Power Platform CLI when a reviewable source tree is
   needed; commit the unpacked source with the corresponding export/version.
4. Review the diff and confirm that no credentials, personal data, or
   environment-specific secrets are included.
5. Validate the reviewed release artifact, then deploy through the approved
   Power Platform ALM process. Use a **managed** solution for downstream
   environments when required by that process.

Example CLI operations (replace names and paths with the reviewed solution):

```bash
pac solution export --name <solution-name> --path <export.zip> --managed false
pac solution unpack --zipfile <export.zip> --folder <unpacked-folder>
pac solution pack --folder <unpacked-folder> --zipfile <release.zip> --packagetype Unmanaged
```

Track the solution unique name, version, export type, and intended environment
with each release. Keep development exports distinct from managed release
artifacts, and never import into production without the normal review and
approval process.

## M4 packaging and publication

1. Confirm the target environment, signed M3 assembly, synchronous Custom API registrations and CRM security configuration. Validate the published model-driven commands separately. The [M3 review](../docs/m3-technical-review.md) records these dependencies and the DEV assembly distinction.
2. Build [PCF01](../docs/m4-technical-review.md#pcf01-dealhealthpanel) and package the control in the intended solution. From the PCF project, `pac pcf push --solution-unique-name SolCSales` is a DEV import option once the active organization and publisher have been verified. Use the approved solution packaging process for release. Bind the control on the Opportunity Summary, publish the form and app, and verify all six bindings in the model-driven host.
3. Build the [Sales Rep Workbench](../src/client/code-apps/SalesRepWorkbench/README.md). For an approved hosted DEV publication, run `pa app push --solution-id <solution-guid>` from the Code App directory after verifying the configured environment and looking up the SolCSales GUID with `pa solution list`. Record the published reference. Stop the local Vite server and verify independent launch, sharing, entitlements and user-scoped Dataverse behavior.
4. Export the updated solution and review its version, PCF control and form binding, app and connection references, Custom API registrations, and environment-specific configuration. Record any Workbench ALM artifact or publication reference delivered separately. Keep credentials, private keys and customer test data out of version control.

See the [M4 acceptance checklist](../docs/m4-technical-review.md#closure-checklist) before marking the release complete.
