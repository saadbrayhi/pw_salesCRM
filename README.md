# VNEXT Sales CRM

A Sales CRM built on Microsoft Power Platform and Dataverse for lead qualification, opportunity management, product pricing, customer relationships, and sales activities. The roadmap includes approval workflows.

Developed as part of the **VNEXT Technologies 2026 Power Platform Internship**, following the official CRM Business Requirements Document and Software Requirements Specification (BRD/SRS v1.4.2).

## Project Objectives

- Centralize customer and sales information.
- Establish a structured and controlled sales lifecycle.
- Enforce business rules through transactional server-side logic.
- Implement role-based security and business unit isolation.
- Maintain consistent pricing, approval governance, and activity history.
- Deliver a maintainable and deployable Power Platform solution.

## Technology Stack

| Technology | Responsibility |
|---|---|
| Microsoft Power Platform | Application platform |
| Microsoft Dataverse | Data management, security, and transactions |
| Model-driven Power Apps | CRM user interface |
| C# / .NET Framework 4.8 | Synchronous plug-ins and Custom APIs |
| Dataverse SDK | Server-side data operations |
| Dataverse Plug-ins | Validation and business rule enforcement |
| Custom APIs | Controlled business operations |
| JavaScript | Client-side command handlers |
| Power Automate | Planned workflow automation and notifications |
| TypeScript, React 16 and Fluent UI 9 | Virtual PCF control on the Opportunity Summary |
| TypeScript, React 19 and Vite | Sales Rep Workbench Code App using the Power Apps SDK |
| Node.js and npm | Client builds, linting and regression tests |
| Power Platform CLI | Environment and solution management |
| Git / GitHub | Source control and collaboration |

## System Architecture

The application follows a layered architecture that separates presentation, business operations, domain logic, infrastructure, and security.

### Client Layer

The model-driven application provides forms, views, dashboards, charts, business process flows, and custom command-bar actions.

[Model-driven web resources](src/client/webresources/README.md) invoke EXT10–EXT12 for protected operations. **PCF01 DealHealthPanel** reads bound Opportunity fields on the Summary form and explains BR30 deal risk. The [Sales Rep Workbench](src/client/code-apps/SalesRepWorkbench/README.md) has two screens. **CA01 Today** shows the signed-in rep’s due work and at-risk or closing deals. **CA02 Qualify** checks saved Lead readiness and calls the same EXT10 action through the generated Power Apps service.

Dataverse enforces record access. Server plug-ins and Custom APIs enforce business validation, authorization, and protected writes.

### Server Layer

The C# backend is responsible for implementing transactional business operations, enforcing data integrity, validating permissions, and preventing unauthorized state changes.

The server architecture separates the following responsibilities:

| Layer | Responsibility |
|---|---|
| Common | Shared constants, exceptions, and reusable definitions |
| Custom API | Explicit business operation entry points |
| Domain | Business rules, calculations, and lifecycle logic |
| Infrastructure | Dataverse SDK integration and execution context |
| Plugins | Event-driven validation and enforcement |
| Security | Business authorization and ownership validation |

Business-critical operations are enforced server-side rather than relying solely on client-side validation or command visibility.

### Data Layer

Microsoft Dataverse provides persistent storage, relationships, security roles, record ownership, auditing, and transactional execution.

The primary business entities include Lead, Opportunity, Account, Contact, Product, Opportunity Line, Approval Request, and native sales activities.

## Repository Structure

```text
docs/
  requirements/                       Local BRD/SRS material and requirements register
  m3-technical-review.md              M3 engineering and verification history
  m4-technical-review.md              M4 implementation and acceptance evidence
solutions/
  export/                             Reviewed Dataverse solution snapshots
  README.md                           Packaging and export workflow
src/
  client/
    webresources/                     Model-driven command JavaScript and input dialog
    pcf/DealHealthPanel/              PCF01 control, manifest and tests
    code-apps/SalesRepWorkbench/      CA01/CA02 app, generated services and tests
  server/vn-crm.s/                    Server solution, source and regression harness
```

The repository maintains application source code and development configuration. Power Platform configuration is maintained within the Dataverse solution and distributed through reviewed solution exports.

Generated build artifacts, restored NuGet packages, local credentials, and private signing keys are excluded from version control.

## Security Model

The CRM uses Dataverse role-based security with business unit and record-level access boundaries.

```text
Root Business Unit
│
├── Platform Administrator
├── Sales Administrator
│
├── Sales A
│   ├── Manager A
│   ├── Representative A1
│   └── Representative A2
│
└── Sales B
    ├── Manager B
    └── Representative B1
```

- **Sales Representatives:** User-level access to individually owned sales records, with broader customer and catalog read permissions where specified.
- **Sales Managers:** Business unit-level access to relevant sales records.
- **Sales Administrator:** Organization-level business access, subject to protected operation restrictions.
- **Platform Administrator:** Environment configuration and technical administration.
- **Automation Worker:** A controlled automation identity with scoped responsibilities, planned for server-side and automation operations.

Server-side authorization supplements native Dataverse privileges on protected operations. The signed-in identity and the Lead’s owner are checked separately during qualification.

## Server-Side Business Operations

The backend implementation follows the official BRD/SRS extension contracts.

### Dataverse Plug-ins

| ID | Component | Responsibility |
|---|---|---|
| PL01 | Master Data Validation | Enforce master data integrity and validation rules |
| PL02 | Sales Guard | Protect sales lifecycle operations and controlled fields |
| PL03 | Activity Protection | Validate native activities and preserve completed history |

### Custom APIs

| ID | API | Responsibility |
|---|---|---|
| EXT10 | `vn_QualifyLead` | Controlled lead qualification |
| EXT11 | `vn_TransitionOpportunity` | Opportunity lifecycle transitions and closure |
| EXT12 | `vn_EditOpportunityLine` | Controlled opportunity line operations |
| EXT13 | `vn_ManageDealApproval` | Approval lifecycle management |

PL01–PL03 and EXT10–EXT12 are implemented. EXT13 is the planned M5 approval API. See the [M3 technical review](docs/m3-technical-review.md) for registration and security details.

## Development Setup

### Prerequisites

- Microsoft Power Platform environment with Dataverse
- Visual Studio or Visual Studio Code
- .NET Framework 4.8 targeting pack and Visual Studio MSBuild with `.slnx` support
- Node.js 24 and npm for the Workbench regression harness
- NuGet package management
- Power Platform CLI
- Plugin Registration Tool
- Git

### Clone the Repository

```bash
git clone https://github.com/saadbrayhi/pw_salesCRM.git
cd pw_salesCRM
```

### Backend Development

Open [vn-crm.s.slnx](src/server/vn-crm.s/vn-crm.s.slnx) and restore its NuGet dependencies. Use the existing local signing key. Run from the repository root with MSBuild on PATH.

```powershell
MSBuild src/server/vn-crm.s/vn-crm.s.slnx /t:Rebuild /p:Configuration=Release /p:EnableProjectDataOnBuild=false
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File src/server/vn-crm.s/Test-M3Remediation.ps1
node --test src/client/webresources/vn_commands.test.js
```

### M4 client development

Follow the [Workbench guide](src/client/code-apps/SalesRepWorkbench/README.md#local-development) for dependency installation, Power Apps Local Play, TypeScript, lint, build and tests. The [M4 review](docs/m4-technical-review.md#pcf01-dealhealthpanel) records the PCF bindings and build steps. See the [solution guide](solutions/README.md) for release packaging.

### Power Platform Authentication

```bash
pac auth create --name CRM-Dev --environment <environment-url>
pac auth list
pac env who
```

Launch the Plugin Registration Tool on Windows:

```bash
pac tool prt
```

Environment-specific configuration must remain separate from application source code.

## Git Workflow

The repository follows a feature-based branching strategy.

| Branch | Purpose |
|---|---|
| `main` | Stable project baseline |
| `develop` | Integration of validated development work |
| `feature/*` | Individual features and business components |
| `fix/*` | Defect corrections |

Features are developed in isolated branches, built and tested, then reviewed through pull requests before integration into `develop`.

Validated milestones are subsequently merged into `main`.

### Commit Convention

The project follows Conventional Commits.

```text
feat(server): implement master data validation
fix(security): enforce business unit authorization
refactor(domain): centralize opportunity calculations
test(plugins): verify protected operation handling
docs: update repository architecture
chore: configure development dependencies
```

## Current Development Status

| Milestone | Status |
|---|---|
| M1 and M2 | Dataverse model, business units, security roles and model-driven CRM are configured. |
| M3 | PL01–PL03, EXT10–EXT12 and model-driven commands are implemented. Prior live and regression evidence is recorded in the [M3 review](docs/m3-technical-review.md). |
| M4 | PCF01, CA01 and CA02 are implemented. The PCF was observed in the published DEV model-driven app. The main Workbench journeys passed DEV Local Play. The Workbench was published to crm.s. Entitlement and launch verification, an updated solution export, and final acceptance remain pending. |
| M5 onward | Approval workflow, automation and later extensions are planned. |

## Engineering Principles

- Server-side enforcement of business-critical rules.
- Least-privilege access and explicit authorization.
- Transactional consistency and data integrity.
- Reusable and maintainable application components.
- Environment-independent configuration.
- Meaningful business errors and correlation-aware diagnostics.
- Traceability between implementation and official requirements.
- Incremental development with verification before release.

## Requirements and Documentation

The official VNEXT CRM BRD/SRS v1.4.2 serves as the authoritative reference for functional requirements, business rules, security privileges, extension contracts, and milestone acceptance criteria.

The PDFs are internal references supplied separately. The [requirements register](docs/requirements/official-requirements-register.json), [M3 technical review](docs/m3-technical-review.md) and [M4 technical review](docs/m4-technical-review.md) record implementation scope and evidence.

## Author

**Saad Brayhi**

Computer Science Student — Lebanese University  
Power Platform Intern — VNEXT Technologies

[GitHub](https://github.com/saadbrayhi)
