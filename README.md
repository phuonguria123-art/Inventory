# Inventory Management System

[![Inventory Management CI](https://github.com/phuonguria123-art/Inventory/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/phuonguria123-art/Inventory/actions/workflows/ci.yml)

Inventory Management System là ứng dụng quản lý kho được xây dựng bằng ASP.NET Core và Angular. Hệ thống quản lý sản phẩm, nhà cung cấp, kho và tồn theo lô, từ nhận hàng theo Purchase Order đến giữ và xuất hàng theo Sales Order.

Mục tiêu của dự án là mô phỏng các nghiệp vụ nhập, xuất, chuyển kho, kiểm kê, giữ hàng và theo dõi lịch sử giao dịch. Dự án tập trung vào nghiệp vụ backend, tính nhất quán dữ liệu và phân quyền, với Angular phục vụ thao tác từ đầu đến cuối.

## Tính năng chính

### Xác thực và phân quyền

- Đăng ký, đăng nhập bằng JWT access token và refresh token.
- Mật khẩu được băm bằng BCrypt.
- Phân quyền theo role và permission bằng policy-based authorization.
- Seed các role `Admin`, `Manager`, `Staff` cùng tập permission tương ứng.
- Angular HTTP interceptor tự gắn access token và xử lý refresh token.
- Dùng chung một refresh request khi nhiều API đồng thời trả về `401`.
- Auth guard và permission guard bảo vệ route phía Angular.

### Quản lý danh mục

- CRUD sản phẩm.
- CRUD kho hàng.
- CRUD nhà cung cấp.
- Quản lý role của người dùng.

### Hoạt động kho

- Theo dõi tồn theo kho và sản phẩm.
- Theo dõi chi tiết tồn theo từng lô hàng.
- Nhập kho theo một hoặc nhiều sản phẩm, mỗi sản phẩm có nhiều lô.
- Xuất kho theo lô, có gợi ý FEFO và cho phép chỉnh số lượng từng lô trước khi xác nhận.
- Chuyển hàng theo lô giữa hai kho.
- Kiểm kê và điều chỉnh tồn theo số lượng thực tế.
- Giữ và hủy giữ hàng theo mã tham chiếu.
- Theo dõi lịch sử giao dịch nhập, xuất, chuyển và điều chỉnh.
- Cảnh báo sản phẩm dưới mức tồn tối thiểu hoặc vượt mức tồn tối đa.
- Cấu hình mức tồn tối thiểu/tối đa riêng cho từng sản phẩm tại từng kho.
- Báo cáo tổng nhập/xuất theo sản phẩm và khoảng thời gian, tổng hợp theo tháng.
- Tự động chuyển reservation hết hạn sang `Expired` và giải phóng lượng đang giữ bằng background worker.

### Purchase Order

- Tạo, xem và cập nhật Purchase Order ở trạng thái nháp.
- Lọc danh sách theo trạng thái, nhà cung cấp, kho nhận và ngày tạo.
- Chuyển trạng thái theo vòng đời đơn mua hàng.
- Hủy đơn chưa hoàn tất.
- Nhận toàn bộ đơn theo từng sản phẩm và nhiều lô hàng.
- Tự động nhập kho và ghi lịch sử giao dịch khi nhận hàng thành công.
- Chống nhận lặp bằng `Idempotency-Key`; retry cùng thao tác không làm tăng tồn lần thứ hai.

### Sales Order

- Tạo và sửa đơn nháp, xem chi tiết và lọc danh sách đơn.
- Xác nhận đơn để giữ hàng theo từng dòng tại kho xuất. Hủy đơn đã xác nhận sẽ giải phóng lượng giữ của đơn đó.
- Chọn đơn đã xác nhận trên màn hình xuất kho để tự gợi ý lô theo FEFO (ưu tiên lô hết hạn sớm nhất). Người dùng có thể đổi lô và chỉnh số lượng từng lô trước khi xuất.
- Xuất toàn bộ đơn trong một lần, cập nhật tồn, hoàn tất lượt giữ và ghi giao dịch theo mã đơn bán.

## Công nghệ sử dụng

### Backend

- .NET 8 và ASP.NET Core Web API
- Entity Framework Core 8
- SQL Server
- Redis (`IDistributedCache`/StackExchange.Redis)
- JWT Bearer Authentication
- BCrypt
- AutoMapper
- Swagger/OpenAPI
- xUnit, ASP.NET Core `WebApplicationFactory` và EF Core InMemory

### Frontend

- Angular 22
- TypeScript và SCSS
- Angular Reactive Forms
- RxJS
- Angular HTTP Interceptor
- Route Guard và Permission Guard
- `@openng/ngx-toastr`

### DevOps và công cụ

- Docker và Docker Compose
- GitHub Actions CI
- GitHub Container Registry (GHCR)
- Git và GitHub
- Swagger/OpenAPI

## Continuous Integration

Repository sử dụng GitHub Actions workflow tại `.github/workflows/ci.yml`. Workflow tự động chạy khi push lên `main`, tạo hoặc cập nhật pull request hướng tới `main`, và có thể được chạy thủ công bằng `workflow_dispatch`.

Pipeline thực hiện ba nhóm kiểm tra:

- **Backend:** cài .NET SDK 8, restore NuGet package, build solution ở cấu hình `Release`, khởi động SQL Server service container và chạy toàn bộ test, bao gồm nhóm relational integration test.
- **Frontend:** cài Node.js 22, cài dependency bằng `npm ci` và build Angular ở cấu hình production.
- **Docker:** sau khi backend và frontend thành công, dùng Docker Buildx để build thử image ASP.NET Core API và Angular SSR từ hai Dockerfile; Docker layer cache được lưu bằng GitHub Actions cache.

Workflow CI chịu trách nhiệm kiểm tra build và test. Workflow `.github/workflows/publish-images.yml` được chạy thủ công bằng `workflow_dispatch` để build và phát hành image API/frontend lên GitHub Container Registry với tag `latest` và `sha-<commit>`. Ứng dụng chưa được tự động deploy lên môi trường public, vì vậy phạm vi hiện tại là **CI và phát hành container image**, chưa phải Continuous Deployment.

Nhánh `main` được bảo vệ bằng ruleset yêu cầu Pull Request và các CI check bắt buộc phải thành công trước khi merge.

## Container image trên GHCR

Hai image của ứng dụng được phát hành tại GitHub Container Registry:

```text
ghcr.io/phuonguria123-art/inventory-api
ghcr.io/phuonguria123-art/inventory-frontend
```

File `compose.deploy.yaml` dùng các image đã phát hành thay vì build lại source tại máy chạy. SQL Server và Redis tiếp tục sử dụng image chính thức từ Microsoft Container Registry và Docker Hub.

Sau khi tạo `.env` từ `.env.example`, có thể pull và chạy thử toàn bộ hệ thống bằng:

```cmd
docker compose -f compose.deploy.yaml pull
docker compose -f compose.deploy.yaml up -d
docker compose -f compose.deploy.yaml ps
```

Mặc định Compose dùng tag `latest`. Có thể chỉ định tag theo commit để chạy lại đúng một phiên bản:

```cmd
set IMAGE_TAG=sha-COMMIT_SHA
docker compose -f compose.deploy.yaml up -d
```

`compose.deploy.yaml` hiện được dùng để xác minh image GHCR trên môi trường local. Repository chưa tuyên bố có môi trường production hoặc URL public.

## Kiến trúc dự án

Backend sử dụng kiến trúc phân tầng. Mỗi project có trách nhiệm riêng nhằm hạn chế phụ thuộc giữa nghiệp vụ và hạ tầng:

```text
aspnet-core/
├── Inventory.Domain          # Entity, enum, domain exception và abstraction cốt lõi
├── Inventory.Application     # DTO, service nghiệp vụ, interface và mapping
├── Inventory.Infrastructure  # EF Core DbContext, migration và repository
├── Inventory.Api             # Controller, authentication, authorization và middleware
└── Inventory.Api.Tests       # Integration test cho các luồng chính
```

Luồng phụ thuộc tổng quát:

```text
HTTP Request
    ↓
Inventory.Api
    ↓
Inventory.Application
    ↓
Domain abstractions
    ↑
Inventory.Infrastructure ─┬→ SQL Server (nguồn dữ liệu chính)
                          └→ Redis (cache dữ liệu đọc)
```

Frontend được đặt trong `angular/inventory`:

```text
angular/inventory/src/app/
├── auth       # Đăng nhập và đăng ký
├── core       # Model, service, interceptor, guard và helper dùng chung
├── layout     # Navbar, sidebar và vùng hiển thị route
└── pages      # Các màn hình danh mục và nghiệp vụ
```

Đây là kiến trúc phân tầng trong một modular monolith; dự án hiện không tách thành microservices.

## Mô hình tồn kho

Bốn thành phần chính của nghiệp vụ kho:

- `InventoryBalance`: tổng tồn của một sản phẩm tại một kho.
- `InventoryItem`: số lượng chi tiết của từng lô hàng thuộc một tồn kho.
- `InventoryTransaction`: lịch sử biến động số lượng của sản phẩm tại từng kho; mỗi giao dịch có thể tham chiếu tới lô cụ thể và mã chứng từ phát sinh.
- `InventoryReservation`: số lượng đang được giữ cho một yêu cầu hoặc mã tham chiếu.

```text
Warehouse + Product
        │
        ▼
InventoryBalance
        ├── InventoryItem        (tồn theo lô)
        ├── InventoryTransaction (lịch sử biến động)
        └── InventoryReservation (lượng đang giữ)
```

Số lượng khả dụng được xác định theo công thức:

```text
AvailableQuantity = QuantityOnHand - ReservedQuantity
```

SQL Server là nguồn dữ liệu chính khi quyết định có thể xuất hoặc giữ hàng hay không. Các thao tác làm thay đổi tồn được xử lý trong transaction để giữ dữ liệu tổng, dữ liệu lô và lịch sử giao dịch nhất quán.

Mức tồn tối thiểu và tối đa được cấu hình trên `InventoryBalance`, vì cùng một sản phẩm có thể cần ngưỡng cảnh báo khác nhau tại từng kho. Bản ghi chưa cấu hình dùng giá trị `null` và không xuất hiện trong danh sách cảnh báo tương ứng.

## Đảm bảo tính nhất quán và độ tin cậy

Các quyết định backend chính của dự án:

- **Transaction:** nhập, xuất, chuyển, kiểm kê, reservation và nhận Purchase Order cập nhật tồn tổng, tồn theo lô cùng lịch sử giao dịch trong một transaction.
- **Invariant tồn kho:** `InventoryBalance.QuantityOnHand` phải bằng tổng `InventoryItem.Quantity` của các lô thuộc bản ghi tồn đó.
- **Optimistic concurrency** dùng `InventoryBalance.RowVersion` để phát hiện xung đột cập nhật tồn và `SalesOrder.RowVersion` để phát hiện xung đột chuyển trạng thái đơn. API trả HTTP `409 Conflict` khi phát hiện xung đột.
- **Idempotency:** thao tác nhận Purchase Order lưu operation record trong cùng transaction; unique constraint trên `(Key, Operation)` là lớp bảo vệ cuối cùng khi client gửi lại request.
- **Global exception handling:** `IExceptionHandler` ánh xạ lỗi validation/not found/conflict/concurrency thành HTTP `400/404/409` và không trả chi tiết exception nội bộ cho lỗi `500`.
- **Background processing:** hosted service xử lý reservation `Active` đã hết hạn theo từng batch, tôn trọng `CancellationToken` và không giải phóng cùng reservation hai lần.

## Luồng nghiệp vụ chính

### Nhập kho

1. Người dùng chọn kho nhận và danh sách sản phẩm.
2. Mỗi sản phẩm phải có ít nhất một lô với mã lô, số lượng và giá vốn.
3. Backend kiểm tra dữ liệu trùng, số lượng và thông tin ngày của lô.
4. Hệ thống tạo hoặc cập nhật `InventoryBalance` và `InventoryItem`.
5. Hệ thống ghi `InventoryTransaction` cho nghiệp vụ nhập.
6. Toàn bộ thay đổi được thực hiện trong cùng một transaction.

### Xuất kho thủ công

1. Người dùng chọn kho và sản phẩm, sau đó tự chọn lô hoặc nhập số lượng cần xuất để nhận gợi ý FEFO.
2. Backend kiểm tra tồn khả dụng hoặc reservation tương ứng.
3. Hệ thống trừ tồn của lô và cập nhật tồn tổng.
4. Reservation được giải phóng khi xuất theo lượt giữ hợp lệ.
5. Hệ thống ghi lịch sử xuất kho.

### Chuyển kho

1. Kiểm tra kho nguồn và kho đích khác nhau.
2. Trừ tồn theo lô tại kho nguồn.
3. Tạo mới hoặc cộng vào lô tương ứng tại kho đích.
4. Cập nhật tồn tổng của cả hai kho.
5. Ghi giao dịch chuyển kho trong cùng một transaction.

### Kiểm kê

1. Người dùng chọn các lô đang tồn tại và nhập số lượng đếm thực tế.
2. Hệ thống tính chênh lệch giữa số lượng hệ thống và số lượng thực tế.
3. Tồn theo lô và tồn tổng được cập nhật theo chênh lệch.
4. Mỗi thay đổi được ghi lại bằng giao dịch điều chỉnh có mã phiếu kiểm kê.

### Giữ hàng

1. Người dùng giữ số lượng sản phẩm theo kho và mã tham chiếu.
2. Hệ thống chỉ cho giữ khi số lượng khả dụng còn đủ.
3. `ReservedQuantity` tăng nhưng `QuantityOnHand` không thay đổi.
4. Khi hủy giữ hoặc xuất hàng theo lượt giữ, số lượng giữ được giải phóng.
5. Background worker định kỳ tìm reservation `Active` quá `ExpiresAt`, chuyển sang `Expired` và giảm `ReservedQuantity` trong transaction.

### Nhận Purchase Order

Vòng đời chính của đơn:

```text
Draft → Sent → Confirmed → Shipping → Received
Draft / Sent / Confirmed / Shipping → Cancelled
```

Khi nhận hàng:

1. Người dùng khai báo một hoặc nhiều lô cho từng dòng sản phẩm.
2. Tổng số lượng các lô phải bằng số lượng đã đặt.
3. Backend thực hiện nghiệp vụ nhập kho tại kho nhận của Purchase Order.
4. Tồn tổng, tồn theo lô và lịch sử giao dịch được cập nhật.
5. Mã Purchase Order được dùng làm tham chiếu cho giao dịch nhập.
6. Đơn chuyển sang trạng thái `Received` sau khi transaction hoàn tất.

Frontend gửi một `Idempotency-Key` cho thao tác nhận hàng. Nếu request bị retry với cùng key và cùng nội dung, backend trả kết quả đã xử lý mà không nhập kho lần thứ hai; nếu cùng key được dùng cho nội dung khác, API trả lỗi xung đột.

Phiên bản hiện tại nhận toàn bộ đơn trong một lần; nhận hàng nhiều đợt được để trong roadmap.

### Xuất theo Sales Order

```text
Draft → Confirmed → Completed
Draft / Confirmed → Cancelled
```

1. Khi xác nhận đơn, backend kiểm tra lượng hàng đủ điều kiện xuất tại kho của đơn và tạo một reservation cho từng dòng. Tồn vật lý chưa thay đổi ở bước này.
2. Khi chọn đơn `Confirmed`, Angular tự gọi gợi ý FEFO cho từng dòng. Người dùng có thể đổi lô và chỉnh lượng xuất từng lô. Tổng lượng phân bổ của mỗi dòng phải bằng số lượng đã đặt.
3. Khi xác nhận xuất, backend kiểm tra lại reservation, lô và số lượng. Trong cùng một transaction, hệ thống trừ tồn tổng và tồn lô, giảm lượng giữ, chuyển reservation sang `Fulfilled`, ghi giao dịch `Issue` với mã đơn làm `Reference` và chuyển đơn sang `Completed`.
4. Khi hủy đơn `Confirmed`, hệ thống giải phóng lượng giữ của đơn và chuyển đơn sang `Cancelled`. Tồn vật lý giữ nguyên.

## Cache Redis

Dự án áp dụng Cache-Aside Pattern có phạm vi cho hai truy vấn cảnh báo `low-stock` và `excess-stock`:

1. API đọc cache bằng cache key đã quy ước.
2. Khi cache miss, dữ liệu được đọc từ SQL Server và ghi lại vào Redis với TTL 5 phút.
3. Các nghiệp vụ thay đổi tồn hoặc ngưỡng cảnh báo sẽ invalidate hai cache liên quan.
4. Nếu Redis tạm thời không khả dụng, lỗi cache được ghi log và API fallback về SQL Server.

Redis không được dùng để quyết định đủ hàng để xuất hoặc giữ; các quyết định ghi dữ liệu luôn dựa trên SQL Server.

## Báo cáo

Màn hình báo cáo biến động tồn cho phép chọn sản phẩm và khoảng thời gian. Backend lọc các giao dịch `Receipt`/`Issue`, nhóm theo năm–tháng và trả projection gồm tổng nhập, tổng xuất cùng chênh lệch. Chuyển kho và điều chỉnh tồn không được tính vào báo cáo nhập/xuất này.

## Xác thực và phân quyền

Backend dùng policy-based authorization với các permission code, ví dụ:

```text
product.read
product.create
inventory.read
inventory.receive
inventory.issue
inventory.transfer
purchase-order.read
purchase-order.receive
```

Sau khi đăng nhập, Angular tải profile chứa role và permission để điều khiển route, menu và nút thao tác. API kiểm tra quyền cho từng request.

Sales Order có sáu quyền riêng gồm `sales-order.read`, `sales-order.create`, `sales-order.update`, `sales-order.confirm`, `sales-order.cancel` và `sales-order.complete`. Gợi ý lô và xác nhận xuất theo đơn yêu cầu cả `sales-order.complete` và `inventory.issue`.

## Yêu cầu môi trường

Có thể chạy dự án trực tiếp bằng SDK/runtime cài trên máy hoặc chạy toàn bộ hạ tầng bằng Docker Compose.

Khi chạy trực tiếp:

- .NET SDK 8
- SQL Server hoặc SQL Server Express
- Redis tương thích Redis protocol (khuyến nghị để kiểm tra cache; API vẫn fallback về SQL Server khi Redis không chạy)
- Node.js tương thích với Angular 22
- npm
- EF Core CLI (`dotnet-ef`) nếu chạy migration bằng command line

Khi chạy bằng container:

- Docker Desktop hoặc Docker Engine có Docker Compose
- .NET SDK 8 và EF Core CLI trên host để áp dụng migration theo hướng dẫn hiện tại

## Cài đặt và chạy dự án

### 1. Clone repository

```cmd
git clone https://github.com/phuonguria123-art/Inventory.git InventoryManagement
cd InventoryManagement
```

### 2. Cấu hình backend

Dự án yêu cầu connection string và JWT signing key. Không nên commit secret thật vào `appsettings.json`; với môi trường development có thể dùng .NET User Secrets:

```cmd
dotnet user-secrets set "ConnectionStrings:DBConnection" "Server=YOUR_SERVER;Database=Inventory;Trusted_Connection=True;TrustServerCertificate=True" --project aspnet-core\Inventory.Api
dotnet user-secrets set "AppSettings:Token" "YOUR_DEVELOPMENT_SIGNING_KEY_AT_LEAST_32_CHARACTERS" --project aspnet-core\Inventory.Api
```

Cấu hình mặc định đang sử dụng:

```text
Issuer:  MyAwesomeApp
Audience: MyawesomeAudience
Frontend origin: http://localhost:4200
Backend chạy trực tiếp: https://localhost:7081
Redis: 127.0.0.1:6379
Reservation expiration interval: 5 phút
```

Có thể thay đổi Redis và chu kỳ xử lý reservation bằng configuration:

```json
{
  "Redis": {
    "Configuration": "127.0.0.1:6379",
    "InstanceName": "InventoryManagement:"
  },
  "ReservationExpiration": {
    "CheckIntervalMinutes": 5,
    "BatchSize": 100
  }
}
```

Nếu chưa cài EF Core CLI:

```cmd
dotnet tool install --global dotnet-ef
```

Áp dụng migration:

```cmd
dotnet ef database update --project aspnet-core\Inventory.Infrastructure --startup-project aspnet-core\Inventory.Api
```

Chạy API:

```cmd
dotnet run --project aspnet-core\Inventory.Api --launch-profile https
```

Swagger có tại:

```text
https://localhost:7081/swagger
```

### 3. Chạy Angular

Mở terminal khác:

```cmd
cd angular\inventory
npm install
npm start
```

Truy cập ứng dụng tại:

```text
http://localhost:4200
```

Nếu thay đổi port backend hoặc frontend, cần cập nhật Angular environment và `Cors:AllowedOrigins` tương ứng.

### 4. Chạy toàn bộ hệ thống bằng Docker Compose

Từ thư mục gốc repository, sao chép file cấu hình mẫu thành `.env`:

```cmd
copy .env.example .env
```

Mở `.env` và thay các giá trị mẫu bằng mật khẩu SQL Server cùng JWT signing key dành cho môi trường development. File `.env` đã được loại khỏi Git và không được commit; `.env.example` chỉ chứa tên biến cùng giá trị minh họa.

Build image và khởi động frontend, API, SQL Server cùng Redis:

```cmd
docker compose up --build -d
docker compose ps
```

Đợi SQL Server sẵn sàng, sau đó áp dụng migration từ máy host. Thay `YOUR_PASSWORD` bằng đúng giá trị `MSSQL_SA_PASSWORD` trong `.env`:

```cmd
dotnet ef database update --project aspnet-core\Inventory.Infrastructure --startup-project aspnet-core\Inventory.Api --connection "Server=localhost,1433;Database=Inventory;User Id=sa;Password=YOUR_PASSWORD;Encrypt=False;TrustServerCertificate=True"
```

Các địa chỉ khi chạy bằng Docker Compose:

```text
Frontend:   http://localhost:4200
Swagger:    http://localhost:7081/swagger
SQL Server: localhost,1433
Redis:      localhost:6379
```

API chạy trực tiếp bằng Visual Studio sử dụng `https://localhost:7081`, còn API container hiện được publish bằng HTTP tại `http://localhost:7081` (`host 7081 → container 8080`).

Xem trạng thái và log:

```cmd
docker compose ps
docker compose logs -f api
```

Dừng và xóa container/network nhưng giữ dữ liệu SQL Server trong named volume:

```cmd
docker compose down
```

Không dùng `docker compose down -v` nếu cần giữ database development, vì tùy chọn `-v` xóa cả volume `inventory-sql-data`.

## Dữ liệu khởi tạo

Migration seed sẵn các role và permission:

- `Admin`: toàn bộ permission.
- `Manager`: quản lý danh mục, hoạt động kho, audit và Purchase Order.
- `Staff`: các quyền đọc và nghiệp vụ kho cơ bản.

Dự án không công khai mật khẩu quản trị mặc định trong repository. Có thể đăng ký tài khoản qua giao diện/API, sau đó gán role bằng luồng quản lý người dùng hoặc dữ liệu development phù hợp.

## API

Swagger mô tả chi tiết request và response. Các nhóm controller chính:

- `Auth`
- `Products`
- `Warehouses`
- `Suppliers`
- `Users`
- `Permissions`
- `Inventory`
- `PurchaseOrders`
- `SalesOrders`

Đối với API được bảo vệ, đăng nhập để lấy access token rồi sử dụng nút **Authorize** trong Swagger với JWT bearer token.

## Kiểm thử

Backend có integration test cho authentication, nghiệp vụ kho, Purchase Order và Sales Order.

```cmd
dotnet test aspnet-core\Inventory.Api.Tests\Inventory.Api.Tests.csproj
```

Các integration test sử dụng xUnit và `WebApplicationFactory`. Nhóm test cơ bản dùng EF Core InMemory; nhóm relational dùng SQL Server thật, chạy migration và dùng Respawn để làm sạch dữ liệu giữa các test. Phạm vi relational test trọng tâm gồm authorization `401/403/thành công`, rollback khi nhận Purchase Order thất bại, idempotency khi hai request dùng cùng key, optimistic concurrency bằng `RowVersion`, cùng invariant tồn tổng bằng tổng tồn theo lô sau nhận PO và xuất kho.

Nhóm `SalesOrderRelationalTests` kiểm tra xác nhận thiếu hàng, hủy và gọi lại thao tác hủy, rollback khi chọn lô không hợp lệ, xuất thành công sau khi chỉnh phân bổ lô, phân quyền và xung đột đồng thời ở cả `InventoryBalance.RowVersion` và `SalesOrder.RowVersion`. Để chạy riêng nhóm này với cấu hình SQL Server dành cho test, dùng lệnh sau.

```cmd
dotnet test aspnet-core\Inventory.Api.Tests\Inventory.Api.Tests.csproj --filter "FullyQualifiedName~SalesOrderRelationalTests"
```

Trong GitHub Actions, backend job khởi động SQL Server service container và truyền connection string test bằng environment variable lấy từ GitHub Secret. Vì vậy các kiểm tra phụ thuộc transaction, foreign key, unique constraint và `RowVersion` cũng được chạy tự động trên CI thay vì chỉ chạy tại máy local.

Kiểm tra build Angular:

```cmd
cd angular\inventory
npm run build
```

Frontend unit test đang được hoàn thiện và chưa được coi là tiêu chí chặn phiên bản portfolio hiện tại.

## Trạng thái dự án

Luồng chính từ nhận Purchase Order nhiều lô đến xác nhận, giữ hàng và xuất theo Sales Order đã được triển khai ở backend và Angular. Luồng xuất theo đơn có gợi ý FEFO và cho phép đổi lô trước khi hoàn tất. Dự án có GitHub Actions CI và phát hành image API/frontend lên GHCR.

Các phần đang tiếp tục hoàn thiện:

- Smoke test toàn bộ luồng chính trên SQL Server từ database sạch.
- Smoke test trên Angular cho các ca Sales Order thiếu hàng khi xác nhận, hủy đơn đã giữ, xuất thất bại và hiển thị nút thao tác theo trạng thái đơn.
- Có thể mở rộng relational test cho chuyển kho và reservation khi phát hiện thêm rủi ro; không đặt mục tiêu coverage 100% cho phiên bản portfolio.
- Bổ sung frontend unit test cho auth, guard và interceptor sau khi các luồng backend chính ổn định.
- Bổ sung ảnh minh họa và dữ liệu demo phục vụ portfolio.

CD và public deployment được đưa xuống ưu tiên sau. Dự án không cần duy trì một server public chỉ để hoàn thành phiên bản CV hiện tại; phần này sẽ được thực hiện khi có nhu cầu demo bằng URL hoặc cần thực hành quy trình triển khai lên môi trường thật.

Tiến độ chi tiết được theo dõi tại [`PROJECT_TASKS.md`](PROJECT_TASKS.md).

## Roadmap

- Mở rộng relational test cho chuyển kho, reservation và database constraint khi có lỗi hoặc rủi ro thực tế cần bảo vệ.
- Mở rộng invariant test cho chuyển kho/kiểm kê nếu các luồng này tiếp tục thay đổi; hai luồng nhận PO và xuất kho đã được kiểm tra trên SQL Server.
- Nhận Purchase Order nhiều đợt.
- Báo cáo giá trị tồn theo kho, hàng chậm luân chuyển và cảnh báo hạn sử dụng nâng cao.
- Bổ sung CD và deployment public khi có nhu cầu demo bằng URL, sau khi lựa chọn được môi trường triển khai và chiến lược rollback phù hợp.
- RabbitMQ và SignalR chưa thuộc phạm vi phiên bản CV hiện tại.

## Phạm vi

Đây là dự án portfolio đang phát triển, không phải sản phẩm production hoàn chỉnh. Mục tiêu hiện tại là thể hiện khả năng xây dựng API .NET, mô hình hóa nghiệp vụ kho, đảm bảo tính nhất quán dữ liệu, triển khai authentication/authorization và tích hợp Angular thành một luồng sử dụng hoàn chỉnh.


