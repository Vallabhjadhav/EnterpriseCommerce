# EnterpriseCommerce Deployment Plan

## Recommended deployment

Use Azure for the application because it supports the existing .NET 10 and SQL Server/EF Core stack with the least code change.

| Component | Azure deployment | Why |
|---|---|---|
| Angular UI | Azure Static Web Apps Free | Free HTTPS hosting and simple GitHub Actions deployment |
| YARP gateway and six .NET APIs | Azure Container Apps | Supports Docker containers, HTTPS, environment secrets, and internal service URLs |
| SQL Server databases | Azure SQL Database free offering | Preserves SQL Server and EF Core migrations without database rewrites |
| CI/CD | GitHub Actions | Builds, tests, publishes images, and deploys through Azure credentials |

The primary deployment target is intended to stay free only while Azure free-usage limits apply. Confirm the Azure subscription, region, free database eligibility, and monthly Container Apps allowance before implementation. Azure Static Web Apps remains suitable for the Angular build.

## Application topology

```text
GitHub
  |
  +-- Azure Static Web Apps --> /api/* --> YARP gateway
                                                |
                                                +--> Identity
                                                +--> Product
                                                +--> Inventory
                                                +--> Order
                                                +--> Payment
                                                +--> Notification

Azure SQL logical server
  +-- IdentityDB
  +-- ProductDB
  +-- InventoryDB
  +-- OrderDB
  +-- PaymentDB
  +-- NotificationDB
```

All public browser traffic should enter the YARP gateway. The Angular application will continue using relative `/api/*`, `/.well-known/*`, and `/connect/*` URLs.

Deploy one Container App per executable:

- `gateway`
- `identity-service`
- `product-service`
- `inventory-service`
- `order-service`
- `payment-service`
- `notification-service`

Use ingress internally for service-to-service apps. Expose only the gateway publicly. Use public HTTPS ingress for external payment callbacks only if Razorpay is enabled.

## Provider mode

Keep the existing Mock payment and Mock notification behavior enabled for the first production deployment.

- RabbitMQ: disabled
- Reliable workflow workers: disabled
- Payment provider: Mock
- Notification provider: Mock
- Real Razorpay credentials: not required for initial deployment
- Azure Communication Services: not required for initial deployment

This avoids new paid or externally managed services during the first rollout.

## Configuration changes

Production configuration must come from Azure Container App environment variables and secrets. Existing local `appsettings.json` and SQL Express behavior must remain unchanged.

Required secret variables:

```text
ConnectionStrings__IdentityDb
ConnectionStrings__ProductDb
ConnectionStrings__InventoryDb
ConnectionStrings__OrderDb
ConnectionStrings__PaymentDb
ConnectionStrings__NotificationDb
Authentication__SigningKey
InternalApiKey
```

Required gateway variables:

```text
ReverseProxy__Clusters__identity__Destinations__identity__Address
ReverseProxy__Clusters__products__Destinations__products__Address
ReverseProxy__Clusters__inventory__Destinations__inventory__Address
ReverseProxy__Clusters__orders__Destinations__orders__Address
ReverseProxy__Clusters__payments__Destinations__payments__Address
ReverseProxy__Clusters__notifications__Destinations__notifications__Address
```

Additional variables:

```text
Authentication__Authority
Authentication__Audience
ASPNETCORE_ENVIRONMENT=Production
Services__OrderService
Services__ProductService
Services__InventoryService
Payments__Provider=Mock
Notifications__Provider=Mock
RabbitMq__Enabled=false
ReliableWorkflow__Enabled=false
```

The JWT signing key must be at least 32 bytes and must be identical across Identity, Gateway consumers, and every API that validates JWTs. The Internal API key must be identical across Order, Inventory, and Payment.

## Implementation phases

### Phase 1: Container preparation

1. Add a Dockerfile to each API and gateway project.
2. Use a multi-stage `mcr.microsoft.com/dotnet/sdk:10.0` build and `mcr.microsoft.com/dotnet/aspnet:10.0` runtime.
3. Build the container context from the repository root so project references are available.
4. Add `/health` liveness endpoints and `/health/ready` database readiness endpoints where practical.
5. Add graceful startup behavior for missing database/secret configuration.
6. Configure production CORS with the final Static Web App origin instead of relying on wildcard CORS.

Do not change local launch URLs or development appsettings.

### Phase 2: Azure database

1. Create one Azure SQL logical server and the six databases.
2. Enable database encryption/TLS and use SQL authentication secrets stored in Azure.
3. Add Azure Container Apps egress access to the SQL logical server by the supported network/firewall mechanism.
4. Store each database connection string separately.
5. Apply migrations in a controlled GitHub Actions job before application revision promotion.

Existing EF migrations can be run with the current `dotnet ef` project structure. Add Payment and Notification migration commands to the migration script; they are currently absent from `scripts/apply-migrations.ps1`.

### Phase 3: Container Apps

1. Create an Azure Container Apps environment.
2. Deploy Identity, Product, Inventory, Order, Payment, and Notification with minimum replica 1.
3. Deploy the YARP gateway last.
4. Set internal/external ingress as described above.
5. Override every hard-coded localhost destination using environment variables.
6. Set all authoritative public authority/issuer URLs to the gateway HTTPS URL.

Scale down or zero replicas for inactive demo services only after the cold-start behavior is verified.

### Phase 4: Angular UI

1. Deploy [frontend/enterprise-commerce-ui/](/d:/E-Commerce/frontend/enterprise-commerce-ui) through Azure Static Web Apps Free.
2. Configure an SPA fallback so Angular routes resolve to `index.html`.
3. Proxy `/api/*`, `/.well-known/*`, and `/connect/*` to the public YARP gateway.
4. Replace the gateway CORS development origin with the exact Static Web App origin.
5. Keep current relative Angular API URLs unchanged.

### Phase 5: CI/CD

Create GitHub Actions workflows for:

- pull request validation: `dotnet build`, Angular build, focused tests
- database migration on a protected production deployment
- container image build/push for each service
- gateway and service revision deployment
- UI build/deployment

Use GitHub environments and protected deployment approvals. Store Azure credentials and database credentials only in GitHub and Azure secrets.

### Phase 6: Verification

Run smoke tests from the public UI and gateway:

- Angular loads and catalog routes resolve
- `/api/products` returns data
- `/api/inventory/availability` returns data
- registration and login succeed
- protected order creation succeeds
- checkout reaches the Mock payment provider
- identity JWT validates in the gateway and APIs
- internal reservation/release endpoints are not reachable through YARP
- payment and notification database migrations complete
- refresh and direct Angular route navigation work

Run database backup/export verification and a rollback test before public use.

## Cost controls

- First deploy only Mock provider and Mock notification modes.
- Leave RabbitMQ disabled.
- Use Azure SQL free-tier limits; do not add extra database products.
- Keep Container Apps resources small and set replica limits.
- Configure budget alerts and Azure Cost Management alerts.
- Remove stopped demo resources after testing.
- Do not enable application insights at high-volume sampling until usage is known.

The Azure free offer can change, so the deployment workflow must validate or report the current quota before provisioning rather than assuming the current limits.

## Fallback if Azure free provisioning is unavailable

Use the following fallback only if Azure SQL's free offering or Container Apps free quota is unavailable:

- UI: Cloudflare Pages or Azure Static Web Apps
- .NET services: Render Web Service containers
- Database: Azure SQL Database free/paid small database, or a managed SQL Server-compatible database

This fallback requires static or open Render egress for SQL firewall configuration and accepts free-tier cold starts and reduced availability.
