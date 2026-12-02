# VNEXT Sales CRM

A structured Sales CRM built on Microsoft Power Platform and Dataverse, designed to manage the complete sales lifecycle through lead qualification, opportunity management, product pricing, customer relationships, and approval workflows.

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
| C# / .NET Framework | Server-side business logic |
| Dataverse SDK | Server-side data operations |
| Dataverse Plug-ins | Validation and business rule enforcement |
| Custom APIs | Controlled business operations |
| JavaScript | Client-side command handlers |
| Power Automate | Planned workflow automation and notifications |
| TypeScript / PCF | Planned custom UI components |
| Power Platform CLI | Environment and solution management |
| Git / GitHub | Source control and collaboration |

## System Architecture

The application follows a layered architecture that separates presentation, business operations, domain logic, infrastructure, and security.

### Client Layer

The model-driven application provides forms, views, dashboards, charts, business process flows, and custom command-bar actions.

JavaScript web resources handle user interactions and will invoke the corresponding Dataverse Custom APIs as server operations become available.

The client is not considered an authoritative security or business validation boundary.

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
pw_salesCRM/
│
├── docs/
│   └── requirements/
│
├── solutions/
│   └── README.md
│
├── src/
│   ├── client/
│   │   └── webresources/
│   │       ├── README.md
│   │       └── vn_commands.js
│   │
│   └── server/
│       └── vn-crm.s/
│           ├── vn-crm.s.slnx
│           │
│           └── vn-crm.s/
│               ├── Common/
│               ├── Custom-Api/
│               ├── Domain/
│               ├── Infrastructure/
│               ├── Plugins/
│               ├── Security/
│               ├── Properties/
│               ├── app.config
│               ├── packages.config
│               └── vn-crm.s.csproj
│
├── .env.example
├── .gitignore
└── README.md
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

Server-side authorization will supplement native Dataverse privileges for protected business operations.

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

These components represent the target server architecture and are implemented incrementally according to the project milestones.

## Development Setup

### Prerequisites

- Microsoft Power Platform environment with Dataverse
- Visual Studio or Visual Studio Code
- Compatible .NET Framework targeting pack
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

Open the server solution:

```text
src/server/vn-crm.s/vn-crm.s.slnx
```

Restore the NuGet dependencies and build the C# project using Visual Studio or MSBuild.

The compiled assembly will be registered in the authorized Dataverse development environment when the corresponding plug-ins are implemented and validated.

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

| Component | Status |
|---|---|
| Dataverse data model | Implemented |
| Model-driven application | Implemented |
| Forms, views, charts, and dashboards | Configured |
| Business Process Flow | Configured |
| Business units and security roles | Configured with initial access testing |
| JavaScript command handlers | Initial placeholders implemented |
| C# backend foundation | In progress |
| Transactional plug-ins | Planned |
| Custom API implementation | Planned |
| Workflow automation | Planned |
| Integration and acceptance testing | Pending |

Current milestone: **M3 — Transactional CRM and Server-Side Business Logic.**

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

Implementation decisions must remain consistent with these requirements.

## Author

**Saad Brayhi**

Computer Science Student — Lebanese University  
Power Platform Intern — VNEXT Technologies

[GitHub](https://github.com/saadbrayhi)