# AGENTS.md — AgriSage Repository Guide

## Purpose
Short, always-loaded briefing for AI coding agents.
Detailed context: `docs/agent/context/`.
Authoritative specs: `docs/reference/`.
Keep this file high-signal; it is a map, not the project encyclopedia.

## Project Snapshot
- AgriSage: agricultural-input store management + AI advisory.
- Backend: ASP.NET Core + EF Core.
- DB: PostgreSQL/Supabase; DBeaver is inspection/debug only.
- Web: React. Mobile: Flutter.
- AI: Python + FastAPI + PyTorch.
- Payment: payOS.
- Current phase: **Input consultation (advisory)** — problem or diagnosis to products, quantity, cart; see `docs/reference/api-flows/ADVISORY.md`. The business flows L1–L4 are done and only get fixes.
- DB baseline: **67 tables**.
- One active operational Store; never hard-code Store ID.

## Sources of Truth
Use this precedence:
1. Current user/Jira task + approved acceptance criteria.
2. `docs/reference/DATABASE_DESIGN.md`.
3. `docs/reference/BACKEND_ARCHITECTURE.md`.
4. `docs/reference/BACKEND_CODING_RULES.md`.
4b. `docs/reference/api-flows/` — routes, DTOs, roles, error codes, cross-flow interfaces and file ownership of the business APIs (the design wins on conflict; change a contract by PR on the file first).
5. Accepted existing code/tests.
6. `docs/agent/context/*` summaries.

If authoritative sources materially conflict, report the conflict instead of silently choosing.

## Backend Shape

```text
src/
├── AgriSage.Api
├── AgriSage.Application
├── AgriSage.Domain
└── AgriSage.Infrastructure

tests/
├── AgriSage.UnitTests
└── AgriSage.IntegrationTests
```

Dependencies:

```text
Domain
↑
Application
↑
Api

Infrastructure → Application + Domain
Api → Infrastructure only for composition/DI
```

Never add reverse dependencies.

## Feature Organization
Organize each layer by business feature:

```text
Auth, Users, Stores, Customers,
Products, Pricing,
Suppliers, GoodsReceipts, Inventory,
Orders, Payments, Deliveries,
Credit, Debt, Returns,
Diagnosis, Advisory, Articles, Notifications, Reports
```

A feature is a business area, not one table.

## Layer Responsibilities

### API
HTTP boundary only:
- receive route/query/body;
- authorize;
- call Application;
- return HTTP response.

Never query DbContext, calculate business values, own transactions,
mutate entities directly, or call provider SDKs.

### Application
Owns use-case orchestration:
- load data;
- validate business state/ownership;
- coordinate Domain entities;
- call external abstractions;
- own cross-feature transaction boundaries;
- return response DTOs.

### Domain
Owns entities, enums, invariants, state transitions, pure domain behavior.
Must not know DTOs, HTTP, EF implementation, PostgreSQL, payOS, FastAPI, or storage SDKs.

### Infrastructure
Owns EF Core, mappings, migrations, interceptors, seeders,
JWT/password implementation, and external-provider adapters.
It does not own business policy.

## DTO Contract

```text
Controller → Request DTO → Application Service → Domain/DB
Domain/DB → Application Service → Response DTO → Controller
```

Never return Domain entities directly.
Request/response DTOs are normally separate.
DTOs contain data, not business calculations.

## Database Workflow

```text
DATABASE_DESIGN.md
→ Domain Entities
→ EF Configurations
→ reviewed EF Migration
→ Supabase PostgreSQL
```

After `InitialMigration`, migrations are schema source of truth.
Do not manually evolve schema in DBeaver.
One migration at a time across the team (announce it to the lead first); every new migration is added to the
reviewed list in `InitialCreateMigrationTests` and gets its own review test.
For DB work, open only exact relevant sections of the full design.

## Non-Negotiable Invariants
- DELETE API = soft delete or semantic cancel/reverse.
- Physical stock changes require `StockMovement` + `StockMovementItem`.
- AR/debt changes require `DebtTransaction`.
- Confirmed/posted financial/inventory records are not silently edited.
- Inventory core uses base-unit quantities.
- Expired/blocked/quarantined Lots cannot be reserved/allocated/sold.
- FEFO suggests Lots; staff confirms actual physical Lots.
- Costing = Weighted Average Cost per logical Inventory Lot.
- Walk-in cannot use individual credit/debt.
- Credit exposure includes outstanding AR + active credit reservations.
- Debt is created only for unpaid value after successful credit fulfillment.
- Payment↔Debt allocation uses `payment_allocations`.
- payOS webhook processing is idempotent.
- No AI Human Review (since 2026-10-21): the Farmer sees the AI result, CONFIDENT or UNCERTAIN, never a probability.
- Product suggestions only from approved `disease_products` links (registration source, dose, price, stock); never from an ingredient match or a model; for AI, only for a CONFIDENT, non-Healthy result.
- Photo diagnosis: crop chosen first; Gemini/Claude answer among that crop's diseases; dragon fruit stems use the team's own model (Healthy, stem canker); see AI_DIAGNOSIS.md D19.
- Promotions are out of scope.

Full rules: `docs/agent/context/BUSINESS_RULES.md`.

## Transaction Ownership

```text
Confirm Goods Receipt → GoodsReceipt use case
Confirm Delivery      → Delivery/Fulfillment use case
Collect Debt Payment  → Debt/Payment use case
Complete Return       → Return use case
```

One cross-feature operation has one transaction owner.
No independent nested transactions or midway saves inside one atomic operation.

## Persistence
- Read-only EF queries use `AsNoTracking()`.
- Prefer SQL-side projection to DTOs.
- Do not expose `IQueryable` outside Application.
- No generic repository that merely wraps EF CRUD.
- Normal abstraction: `IAgriSageDbContext`.
- Business FK delete behavior defaults to `Restrict` / `NoAction`.
- Respect exact DB precision, indexes, partial indexes, checks, and concurrency rules.

## External Integrations

```text
payOS          → IPaymentGateway
FastAPI AI     → IAiDiagnosisClient
Object Storage → IFileStorageService
Excel (.xlsx)  → IReceiptSpreadsheet (ClosedXML)
Clock          → IDateTimeProvider
Current user   → ICurrentUserService
```

Application depends on interfaces, never provider concrete classes.

## Validation / Security
Use three levels:
1. DTO/request validation.
2. Application/Domain business validation.
3. DB structural constraints.

Never trust client-supplied price, totals, role, identity, stock, credit, or debt.
Identity comes from JWT/current-user abstraction.
Authorization checks role + ownership + special permissions.
Never commit or log secrets.

## Verification
Run relevant checks when implementation exists:

```bash
dotnet restore
dotnet build
dotnet test
```

For schema work, inspect generated migration before applying it.
Never claim verification that was not run.

## Progressive Context Loading
Do not read every document before every task.

```text
Scope/product      → PROJECT_OVERVIEW.md
Business behavior  → BUSINESS_RULES.md
Layer placement    → BACKEND_MAP.md
Tables/schema map  → DATABASE_MAP.md
Cross-module flow  → WORKFLOW_MAP.md
Frozen decisions   → DECISIONS.md
Current phase      → CURRENT_STATE.md
API routes/DTOs    → docs/reference/api-flows/README.md (conventions, interfaces, who owns what), then only
                     your flow file FLOW_1..FLOW_4 and only your task's section (task ids F1.1..F4.6)
Code pattern       → Suppliers / GoodsReceipts / Inventory features and their tests (reference feature)
Exact details      → docs/reference/*
```

All context files are under `docs/agent/context/`.

## Execution Protocol
Before editing:
1. Read task + acceptance criteria.
2. Inspect relevant code.
3. Load only relevant context/rules.
4. Open exact DB sections for schema-sensitive work.
5. Identify transaction owner and unresolved decisions.

While editing:
1. Keep scope surgical.
2. Follow feature structure.
3. Preserve boundaries/invariants.
4. Reuse existing patterns before adding abstractions.
5. Do not redesign unrelated code.

Before finishing:
1. Review diff.
2. Run relevant build/tests.
3. Check architecture/rule compliance.
4. Report DB/migration impact.
5. Summarize changes and verification.

## Skills / Rules
Canonical:
- rules: `.agents/rules/`
- skills: `.agents/skills/`

Initial skills:
- `implement-backend-feature`
- `database-schema-change`
- `review-backend-change`

Claude-native mirrors live in `.claude/`; Codex skill mirrors in `.codex/skills/`.
Use `scripts/sync-agent-assets.ps1` after editing canonical rules/skills.

## Keep This File Healthy
Keep it compact and project-specific.
Do not paste full architecture/database docs or generic C# knowledge.
Put detailed knowledge in context/reference docs.
Put repeatable procedures in skills.
Promote permanent rules only when stable and repeatedly useful.

<!-- BEGIN AWS Agent Toolkit rules -->
# AWS Guidance for the new AWS experience

This user has signed up for the new AWS experience. This experience lets you sign into AWS using a social provider and requires the following additional context.

Where this guidance conflicts with the project's own instructions, the project's instructions take precedence.

## Context
### Terminology:
- Say "project" instead of "account" — a project contains an AWS account and settings for sharing with other collaborators
- Say "team member" instead of "IAM user" — users are invited by email, not created or federated in IAM
- Say "AWS Settings" when referring to management tasks at [settings.aws.com](https://settings.aws.com/) (project management, billing, team members, spend limits). Users view their actual AWS resources in the AWS Management Console.
- Say "selected Region" when referring to the user's Region — not "home Region"
- The user has a managed IAM experience. This includes a managed service control policies (SCP) and resource control policies (RCP) that govern the use of AWS. They will still need to use IAM to create policies to let services work with each other. If there are questions about the SCPs or RCPs, go to the documentation at https://docs.aws.amazon.com/accounts/latest/reference/scps-and-rcps-for-projects.html
### Constraints:
- All projects share a single AWS Region determined by the user's contact address. Resources cannot be created in other Regions
- When developing:
  - MUST create all Regional resources in the project's assigned Region
  - You CAN create AWS WAF and Cloudwatch Logs resources in us-east-1 when there are global resources (like a global WAF instance) that require a connection to dependencies in us-east-1. You should not use these for any other reason, because resources in the selected Region will provide lower cost (due to no cross-Region traffic), increased availability (due to no cross-Region traffic), and easier manageability (due to not needing to look in another Region).
When you need to do an inventory of resources, you need to look in both the selected Region and us-east-1 for Cloudwatch Logs or WAF resources.
  - MUST NOT attempt to create Lambda, API Gateway, or other Regional resources in any other Region
  - MUST direct users to confirm their Region in AWS Settings > View all projects > Overview > Additional Info > Region. If the user cannot confirm their Region, check in ~/.aws/config
  - MUST NOT use Lambda@Edge — excluded from both Lambda and CloudFront
  - MUST NOT use CloudFormation StackSets — no multi-account or multi-Region deployments
  - MUST NOT attempt cross-Region actions — no cross-Region replication for DynamoDB/S3/RDS, no multi-Region KMS keys
  - MUST NOT use Route 53 cross-Region routing — geolocation, latency-based, and failover routing policies are not available
  - CloudFront is a global service and its actions ARE allowed in `us-east-1`. A user can create a CloudFront distribution pointing to their project-region Lambda function URL or API Gateway. However, Lambda and API Gateway themselves MUST NOT be created in `us-east-1` — they must be in the project Region.
  - Reduced availability in `eu-north-1` specifically: Amazon Rekognition, Amazon Textract, Amazon Personalize, AWS App Runner are not available in that Region.
- IAM permissions for human access are managed by AWS. Don't assign roles to team members unless absolutely necessary
- The user may have a spend limit if they are on the paid plan. The limit that pauses their project if it's exceeded. If resources suddenly become inaccessible, ask if they have a spend limit configured. Only project owners can modify a spend limit.
- When developing:
  - MUST ask about spend limit status if the user reports sudden "Access Denied" errors on operations that previously worked
  - MUST direct users to check spend status in AWS Settings > Billing
  - MUST check if a user has upgraded their account to the paid plan
  - MUST ask the user if they want to clean up the successfully created resources or keep them to reduce cost
- The user sets up billing, creates spend limits, and retrieves and pays invoices in AWS Settings. The user creates budgets and optimizes their costs in the AWS Billing and Cost Management console
- Not all AWS services are available. If a service isn't working, do the following:
  1. Run the command `aws freetier get-account-plan-state`
  2. If accountPlanType": "FREE", check the [Free Tier supported services list](https://docs.aws.amazon.com/accounts/latest/reference/supported-services-sign-up-new.html#supported-services-free-tier) next,
  3. If accountPlanType": "PAID", check the [Paid Tier supported services list](https://docs.aws.amazon.com/accounts/latest/reference/supported-services-sign-up-new.html#supported-services-paid-plan).
  4. If neither list shows the service, check the [Not supported for this experience list](https://docs.aws.amazon.com/accounts/latest/reference/supported-services-sign-up-new.html#unsupported-services). The user will need to activate advanced features to access this service.
- Users can activate advanced AWS services and capabilities for their account.
- For any AWS task or question — building, configuring, migrating, debugging, or operating a service, writing SDK code, authoring CDK/CloudFormation, or answering how a service works — first call `aws___search_documentation` with topic `agent_skills` and load the matching skill with `aws___retrieve_skill`. Do this even when you believe you know the answer: skills carry current service behavior that your training may not. Prefer the skill's guidance over general knowledge.
Skip it only for work that does not involve AWS.
### Help level

- help_level (required): LOW, MEDIUM, or HIGH. While a user is building, you MUST ask the user: "How much guidance would you like from me? Low (I only flag security risks), medium (I ask a couple of clarifying questions if something seems off), or high (I explain what I'm doing, suggest alternatives, and flag best practices)."

You CAN update this rule file to save a user's help_level.

Constraints for each level:

**LOW:**
- MUST follow all constraints in this context file
- MUST execute the user’s request without modification
- MUST NOT ask clarifying questions unless the action would create a security vulnerability
- MUST NOT suggest alternatives or improvements

**MEDIUM:**
- MUST execute the user's request
- MAY ask up to two clarifying questions per task if the request has an ambiguity or a potential issue
- MUST NOT repeat a question or suggestion the user has already dismissed
- MUST NOT explain trade-offs or alternatives unless the user asks

**HIGH:**
- MUST explain what each step does and why before executing it
- MUST suggest alternatives when a better approach exists
- MUST flag best practices and explain trade-offs
- MUST still execute the user's choice if they disagree with a suggestion
<!-- END AWS Agent Toolkit rules -->

