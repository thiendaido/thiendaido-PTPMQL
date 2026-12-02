# Quản trị vai trò và phân quyền động

## Thành phần

- `ApplicationRole` bổ sung mô tả cho Identity role; `ApplicationUser.DisplayName` phục vụ tìm kiếm người dùng.
- `PermissionDefinition` lưu danh mục `Controller.Action`; `RolePermission` gán một quyền cho một role, có khóa ghép và khóa ngoại cascade.
- `PermissionCatalogService` đọc các MVC action từ `IActionDescriptorCollectionProvider` khi ứng dụng khởi động, thêm quyền mới và xóa quyền không còn action tương ứng. Việc xóa cũng thu hồi các gán quyền cũ.
- `DynamicPermissionFilter` kiểm tra `[AllowAnonymous]`, yêu cầu đăng nhập và kiểm tra một truy vấn `EXISTS` có chỉ mục trên mỗi action MVC. Không cache để việc thu hồi quyền có hiệu lực ngay; role `Admin` là superuser và không thể bị xóa/đổi tên/thu hồi khỏi tài khoản bootstrap.
- `RoleManagementService` cung cấp CRUD role, thay đổi role người dùng có transaction, và lưu ma trận quyền. Không xóa role đang có người dùng hoặc quyền liên kết.
- Các trang quản trị: `/Administration/Roles`, `/Administration/Users`, `/Administration/Permissions`.

Các MVC action yêu cầu đăng nhập và được cấp quyền động, trừ action/controller có `[AllowAnonymous]`. Razor Pages của Identity không đi qua MVC filter. `AdministrationController` có thêm `[Authorize(Roles = "Admin")]`.

## Cập nhật schema

Migrations được tạo cho provider hiện tại của dự án (SQLite):

```powershell
dotnet ef migrations add AddDynamicRolePermissions --project .\DemoMVC\DemoMVC\DemoMVC\DemoMVC.csproj --output-dir Migrations
dotnet ef database update --project .\DemoMVC\DemoMVC\DemoMVC\DemoMVC.csproj
```

`Program.cs` hiện gọi `Database.MigrateAsync()` lúc khởi động, vì vậy môi trường triển khai cũng tự áp dụng migration. Nên backup database trước khi deploy.

## Tài khoản quản trị bootstrap

Đặt thông tin bằng User Secrets (không đưa mật khẩu vào source control):

```powershell
dotnet user-secrets set "AdminBootstrap:Email" "admin@example.com" --project .\DemoMVC\DemoMVC\DemoMVC\DemoMVC.csproj
dotnet user-secrets set "AdminBootstrap:Password" "<strong-password>" --project .\DemoMVC\DemoMVC\DemoMVC\DemoMVC.csproj
```

Hoặc dùng biến môi trường `AdminBootstrap__Email` và `AdminBootstrap__Password`. Lúc khởi động, initializer tạo các role mặc định, xác nhận email tài khoản bootstrap, gán `Admin`, đồng bộ danh mục action và cấp toàn bộ quyền cho role Admin. Password chỉ cần thiết khi tài khoản bootstrap chưa tồn tại.

## Kiểm thử thủ công

1. Đăng nhập bằng tài khoản bootstrap, mở `/Administration/Roles` và tạo role thử nghiệm.
2. Trong `/Administration/Users`, gán role đó cho tài khoản thử nghiệm; có thể nhập tên hiển thị tại màn hình sửa user.
3. Trong `/Administration/Permissions`, chọn role thử nghiệm và chỉ cấp `Student.Index` (hoặc action mong muốn).
4. Đăng nhập bằng tài khoản thử nghiệm: action được chọn phải chạy; truy cập action MVC chưa được cấp phải chuyển đến trang AccessDenied/403. Người dùng chưa đăng nhập phải được chuyển đến trang Login.
5. Gán thêm quyền rồi thử lại; bỏ quyền và thử lại ngay để xác nhận không có cache quyền cũ.
6. Thử xóa role đang được dùng, đổi/xóa role Admin, và tự gỡ Admin: các thao tác phải bị từ chối.

## SQL Server

Workspace này hiện cấu hình `UseSqlite`, và migration gốc chứa SQL riêng cho SQLite. Vì migration EF phụ thuộc provider, không được áp dụng trực tiếp các migration SQLite vào SQL Server. Để chuyển môi trường sang SQL Server cần cài `Microsoft.EntityFrameworkCore.SqlServer` cùng phiên bản EF Core 10, đổi cấu hình provider/connection string, sau đó tạo và kiểm tra một bộ migration SQL Server riêng; nếu cần giữ dữ liệu, lập kế hoạch chuyển đổi dữ liệu trước khi triển khai. Các entity, index, quan hệ và truy vấn của phần phân quyền không phụ thuộc trực tiếp SQLite.

## Nhập Excel

- Package `ClosedXML` tạo mẫu `.xlsx` và đọc dữ liệu; giới hạn file 5 MB, 5.000 dòng và tổng kích thước giải nén ZIP.
- `/ExcelImport` quét entity EF có bảng và khóa chính, loại trừ toàn bộ Identity, bảng `AspNet...`, `PermissionDefinition`, `RolePermission`, entity keyless/owned và khóa ngoại shadow.
- Header phải khớp tên thuộc tính trong file mẫu. Cột do database sinh và concurrency token không được nhập; ghi chú trên cột gợi ý kiểu dữ liệu, regex và quan hệ khóa ngoại.
- Các quyền cần cấp tại `/Administration/Permissions`: `ExcelImport.Index`, `ExcelImport.Template`, `ExcelImport.Preview`, `ExcelImport.CommitAppend`, `ExcelImport.CommitOverwrite`. Overwrite có quyền riêng và checkbox xác nhận bắt buộc.
- Preview được giữ trong memory cache 15 phút (mỗi user một preview) và ràng buộc với user đã tải file. Cần cùng một instance xử lý preview và commit; nhiều instance cần sticky sessions hoặc kho staging dùng chung có kiểm soát. Commit không nhận entity từ trình duyệt, dùng transaction serializable, và rollback toàn bộ nếu DB từ chối ghi.
- Overwrite cập nhật các dòng trùng khóa chính và thêm dòng mới; không xóa dòng khác hay truncate bảng. Backup dữ liệu và giới hạn quyền Overwrite.
- Dự án hiện chạy SQLite. Service dùng EF Core chung, nhưng triển khai SQL Server yêu cầu provider/connection string và bộ migration SQL Server riêng; không dùng lại migration SQLite.
