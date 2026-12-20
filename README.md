# EnterpriseCommerce

EnterpriseCommerce is a JWT-first .NET 10 and Angular e-commerce application with separate Identity, Product, Inventory, and Order services behind a YARP API gateway.

## Technology

- ASP.NET Core 10 Web API
- Entity Framework Core 10 and SQL Server/SQL Express
- JWT bearer authentication
- ASP.NET Core Identity for user and role storage
- YARP reverse proxy
- Angular standalone components
- SQL Server Express with Windows Authentication

## Solution layout

```text
D:\E-Commerce
  Services/
    IdentityService/
    ProductService/
    InventoryService/
    OrderService/
  Gateway/ApiGateway/
  frontend/enterprise-commerce-ui/
  Database/seed-test-data.sql
  scripts/set-db-env.ps1
  scripts/apply-migrations.ps1
  MIGRATIONS.md
```

## Development endpoints

| Component | URL |
|---|---|
| Angular UI | `http://localhost:4200` |
| YARP gateway | `https://localhost:7000` |
| IdentityService | `https://localhost:7101` |
| ProductService | `https://localhost:7201` |
| InventoryService | `https://localhost:7301` |
| OrderService | `https://localhost:7401` |
| PaymentService | `https://localhost:7501` |
| NotificationService | `https://localhost:7601` |

## SQL Server setup

Server: `localhost\SQLEXPRESS`

Authentication: Windows Authentication

| Database | Context |
|---|---|
| `IdentityDB` | `EnterpriseIdentityDbContext` |
| `ProductDB` | `ProductDbContext` |
| `InventoryDB` | `InventoryDbContext` |
| `OrderDB` | `OrderDbContext` |

Configure the migration environment variables in the current PowerShell session:

```powershell
cd D:\E-Commerce
.\scripts\set-db-env.ps1
```

Apply all migrations:

```powershell
.\scripts\apply-migrations.ps1
```

See [MIGRATIONS.md](MIGRATIONS.md) for individual migration and update commands.

## Seed test data

The SQL Express seed script creates test products and inventory rows:

```powershell
sqlcmd -S localhost\SQLEXPRESS -E -i D:\E-Commerce\Database\seed-test-data.sql
```

Identity users and roles are seeded through the development-only endpoint:

```powershell
curl.exe -k -X POST `
  -H "X-Seed-Key: development-only-seed-key-change-in-production" `
  https://localhost:7101/api/auth/seed-test-users
```

Test accounts:

| Role | Email | Password |
|---|---|---|
| Admin | `admin@enterprisecommerce.local` | `Admin123!` |
| Seller | `seller@enterprisecommerce.local` | `Seller123!` |
| Customer | `customer@enterprisecommerce.local` | `Customer123!` |

Public registration creates a Customer account.

## Run the application

Run every backend and frontend command in a separate terminal.

### Identity

```powershell
cd D:\E-Commerce
dotnet run --project Services\IdentityService\IdentityService.API\IdentityService.API.csproj --urls "https://localhost:7101"
```

### Product

```powershell
cd D:\E-Commerce
dotnet run --project Services\ProductService\ProductService.API\ProductService.API.csproj --urls "https://localhost:7201"
```

### Inventory

```powershell
cd D:\E-Commerce
dotnet run --project Services\InventoryService\InventoryService.API\InventoryService.API.csproj --urls "https://localhost:7301"
```

### Order

```powershell
cd D:\E-Commerce
dotnet run --project Services\OrderService\OrderService.API\OrderService.API.csproj --urls "https://localhost:7401"
```

### Gateway

```powershell
cd D:\E-Commerce
dotnet run --project Gateway\ApiGateway\ApiGateway.csproj --urls "https://localhost:7000"
```

### Angular

```powershell
cd D:\E-Commerce\frontend\enterprise-commerce-ui
npm start -- --proxy-config proxy.conf.json
```

Open `http://localhost:4200`.

## Authentication flow

1. A public user registers with `POST /api/auth/register`.
2. The user signs in with `POST /api/auth/login`.
3. The IdentityService returns a JWT access token and the user's role list.
4. Angular keeps the token in memory and adds it to protected `/api/*` requests with the Bearer interceptor.
5. Protected APIs validate issuer, audience, signing key, expiry, `sub`, and `role`.
6. Admin/Seller product management and Admin order management use role authorization.

Development login endpoint:

```http
POST https://localhost:7000/api/auth/login
Content-Type: application/json

{
  "email": "customer@enterprisecommerce.local",
  "password": "Customer123!"
}
```

Use the returned `accessToken` as:

```text
Authorization: Bearer <access-token>
```

Do not use localStorage/sessionStorage for the access token. Replace the development symmetric key with secure production key management.

## Public catalog flow

The Angular application opens on `/products`.

Users can:

- Search products by name
- Filter by category and price range
- Sort by name or price
- Use pagination
- View live inventory availability
- Register or sign in
- Buy an available product

Product query parameters:

```text
GET /api/products?pageNumber=1&pageSize=12
GET /api/products?search=laptop
GET /api/products?category=Electronics
GET /api/products?minPrice=1000&maxPrice=100000
GET /api/products?sortBy=price&sortOrder=asc
GET /api/products?isActive=true
```

## Seller and Admin product management

Seller and Admin users can:

- Add products
- Edit products
- Delete products
- Set stock/inventory availability
- Activate or deactivate products

Protected product endpoints:

| Method | Path | Policy |
|---|---|---|
| POST | `/api/products` | Admin or Seller |
| PUT | `/api/products/{id}` | Admin or Seller |
| DELETE | `/api/products/{id}` | Admin or Seller |
| PUT | `/api/inventory/availability/{productId}` | Admin or Seller |
| DELETE | `/api/inventory/availability/{productId}` | Admin or Seller |

Deleting a product is blocked when its inventory record has active reservations.

## Inventory and order flow

1. A Customer buys an active product.
2. OrderService loads the authoritative product name and price from ProductService.
3. OrderService sends an internal inventory reservation request to InventoryService.
4. InventoryService creates the reservation and updates available/reserved quantities.
5. OrderService stores the reservation ID and marks the order `InventoryReserved`.
6. Insufficient stock returns `409 Conflict`.
7. Cancellation releases every reservation.
8. Successful release changes the order to `Cancelled`.
9. Idempotent release handling prevents duplicate stock restoration.

Public inventory availability:

```text
GET /api/inventory/availability
GET /api/inventory/availability/{productId}
```

Internal InventoryService endpoints require `X-Internal-Api-Key`:

```text
POST /internal/inventory/reservations
GET  /internal/inventory/reservations/{id}
POST /internal/inventory/reservations/{id}/release
```

Do not expose internal endpoints through YARP or Angular.

## Order endpoints

| Method | Path | Access |
|---|---|---|
| POST | `/api/orders` | Authenticated Customer/Admin |
| GET | `/api/orders` | Current user's orders |
| GET | `/api/orders/{id}` | Owner or Admin |
| POST | `/api/orders/{id}/cancel` | Owner or Admin |
| GET | `/api/orders/{id}/history` | Owner or Admin |
| GET | `/api/orders/admin` | Admin |

Create order request example:

```json
{
  "items": [
    {
      "productId": "11111111-1111-1111-1111-111111111111",
      "quantity": 2
    }
  ]
}
```

## Build and verify

Backend:

```powershell
cd D:\E-Commerce
dotnet build EnterpriseCommerce.slnx
```

Frontend:

```powershell
cd D:\E-Commerce\frontend\enterprise-commerce-ui
npm run build
```

Quick smoke checks:

```powershell
curl.exe -k -o NUL -w "Identity:%{http_code}" https://localhost:7101/.well-known/openid-configuration
curl.exe -k -o NUL -w "Gateway:%{http_code}" https://localhost:7000/api/products
curl.exe -o NUL -w "UI:%{http_code}" http://localhost:4200/products
```

## Secrets and Git

The root `.gitignore` excludes development appsettings, local environment files, build output, node modules, Angular output, IDE files, and local secret files.

Before committing or deploying:

- Replace development signing keys
- Replace development internal API keys
- Use a secure secret store or environment variables
- Rotate credentials if previously exposed
- Do not store JWT access tokens in browser localStorage or sessionStorage
