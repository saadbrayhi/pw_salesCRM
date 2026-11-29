# Power Platform solutions

Power Platform components are configured in the development environment and
captured in solution exports for review, backup, and deployment. Keep solution
artifacts here; do not use temporary scripts or direct metadata dumps as a
substitute for a solution export.

There are no solution exports in this repository yet. The first export should
be reviewed before it is committed, especially for environment-specific values,
connection references, environment-variable values, or other sensitive
configuration.

## Recommended workflow

1. Make and validate changes in the designated development environment.
2. Export the solution as **unmanaged** for development/source control.
3. Unpack the export with Power Platform CLI when a reviewable source tree is
   needed; commit the unpacked source with the corresponding export/version.
4. Review the diff and confirm that no credentials, personal data, or
   environment-specific secrets are included.
5. Build and validate the release artifact, then deploy through the approved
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
approval process. Repository cleanup does not connect to or modify any
Power Platform environment.
