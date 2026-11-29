# VNEXT Sales CRM

VNEXT Sales CRM is a Microsoft Power Platform project intended to support a
structured sales process in Dataverse, from lead qualification through
opportunity management, product lines, and approval workflows.

## Technology and architecture

- **Platform:** Microsoft Dataverse and model-driven Power Apps.
- **Client source:** JavaScript using the Power Apps Client API.
- **Solution management:** Power Platform solutions, maintained in the
  development environment and exported for source control and deployment.
- **Planned server extensions:** C# Dataverse plug-ins and Custom APIs. These
  are not implemented in this repository yet.

The client command handlers live in
[`src/client/webresources/vn_commands.js`](src/client/webresources/vn_commands.js).
Power Apps command-bar actions can bind to the `VN.Commands` functions. At
present, each handler displays an “unavailable” message; none invokes a
Dataverse operation. Server-side validation and business operations will be
added with the corresponding plug-ins or Custom APIs rather than trusted to
client code.

Forms, views, dashboards, charts, security roles, and other environment
configuration are maintained in Power Platform and should be represented by
reviewed solution exports. No solution export is currently committed here.

## Repository structure

```text
src/client/webresources/  Active JavaScript command handlers
docs/requirements/        Preserved requirements register
solutions/                Solution export and source-management guidance
```

The requirements register is retained at
[`docs/requirements/official-requirements-register.json`](docs/requirements/official-requirements-register.json).
Its source PDF is available outside this repository and was not moved or
modified during cleanup.

## Implementation status

The repository currently contains the client-side command-handler scaffold
only. Lead qualification, opportunity transitions, product-line operations,
approvals, C# plug-ins, Custom APIs, and automated CRM behavior tests are not
implemented here. This is a foundation for M3 work, not a claim that those
workflows are functional.

## Configuration, validation, and deployment

The JavaScript file has no package dependencies or build step. Check its syntax
with Node.js:

```bash
node --check src/client/webresources/vn_commands.js
```

To configure the current client source, add it as a JavaScript web resource to
the development solution and bind the appropriate command-bar actions to the
`VN.Commands` function names. Validate changes in a non-production environment.
Solution export, unpacking, and release guidance is in
[`solutions/README.md`](solutions/README.md).

The current source requires no local Dataverse connection or credentials.
`.env.example` is a placeholder for future local tooling; it is not read by the
command handlers. Never commit credentials, tokens, customer data, or
environment-specific secrets.

## Security architecture

Dataverse security roles, privileges, ownership, and environment policies
remain authoritative and are configured in Power Platform. Client-side
JavaScript is not a security boundary: users can bypass or alter browser code.
Future Custom APIs and plug-ins must validate caller permissions, record state,
and business rules on the server before making changes. No such server-side
authorization implementation is included yet.
