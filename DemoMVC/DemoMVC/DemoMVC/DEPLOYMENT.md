# Triển khai tự động lên RunASP.NET

Workflow [`.github/workflows/deploy-runasp.yml`](../../.github/workflows/deploy-runasp.yml)
chạy khi push lên `main` hoặc `master` (và có thể chạy thủ công trong GitHub
Actions). Workflow cài .NET SDK 10, restore, build Release, publish và đồng bộ
thư mục publish lên hosting qua FTPS.

## 1. Xác nhận khả năng hosting

Trong control panel hoặc với RunASP.NET support, xác nhận:

- Gói hosting chạy được ứng dụng ASP.NET Core `net10.0`; nếu cần, xác nhận
  framework-dependent publish được hỗ trợ.
- Host cung cấp FTP/FTPS, hostname, username, password và đường dẫn thư mục gốc
  của website. Ưu tiên FTPS; chỉ chọn `ftp` nếu nhà cung cấp yêu cầu rõ ràng.
- Có thể cấu hình các biến môi trường runtime, đặc biệt
  `ConnectionStrings__DefaultConnection`, `AdminBootstrap__Email` và
  `AdminBootstrap__Password`. GitHub Secrets bên dưới chỉ cấp quyền upload,
  không tự cấu hình biến môi trường cho tiến trình web.
- Website được cấu hình khởi động ứng dụng ASP.NET Core tại thư mục đích.

Không suy ra đường dẫn FTP, cổng hay giao thức từ địa chỉ website; lấy đúng giá
trị trong control panel hoặc từ nhà cung cấp. URL HTTP của website không chứng
minh rằng FTPS hoặc .NET 10 đã được bật.

## 2. Thêm GitHub Actions Secrets

Mở **Settings → Secrets and variables → Actions → New repository secret** và
thêm:

| Secret | Giá trị |
| --- | --- |
| `RUNASP_FTP_SERVER` | Hostname FTP/FTPS do RunASP.NET cấp, không điền URL website |
| `RUNASP_FTP_USERNAME` | Tên tài khoản FTP |
| `RUNASP_FTP_PASSWORD` | Mật khẩu FTP |
| `RUNASP_FTP_SERVER_DIR` | Thư mục ứng dụng trên host; dùng đúng định dạng và dấu `/` cuối theo yêu cầu của host |
| `RUNASP_FTP_PROTOCOL` | Tuỳ chọn: `ftps` (mặc định), `ftp` hoặc `ftps-legacy` nếu host yêu cầu và action hỗ trợ |

Không đặt mật khẩu database, SMTP hoặc bootstrap admin trong workflow. Cấu hình
chúng trong phần environment variables của hosting. Các tên ASP.NET Core tương
ứng gồm `ConnectionStrings__DefaultConnection`, `AdminBootstrap__Email`,
`AdminBootstrap__Password`, `ASPNETCORE_ENVIRONMENT` và các cài đặt SMTP như
`Smtp__Host`, `Smtp__Port`, `Smtp__UserName`, `Smtp__Password` và
`Smtp__FromEmail`.

## 3. Cấu hình ứng dụng và database

**Lưu ý:** project hiện tại dùng SQLite (`Microsoft.EntityFrameworkCore.Sqlite`
và `Data Source=students.db`), không phải SQL Server. Workflow không thay đổi
database provider. Nếu hosting chỉ cấp SQL Server, cần chuyển provider, package,
cấu hình và migration trước khi triển khai; không chỉ đổi chuỗi kết nối.

Project gọi `Database.MigrateAsync()` lúc khởi động. Hãy sao lưu database trước
khi phát hành migration mới. Sau thay đổi model, tạo migration và commit cả các
file migration:

```powershell
dotnet ef migrations add <MigrationName>
```

Vì workflow không upload `appsettings*.json`, hãy cấu hình các giá trị cần thiết
trên hosting. Với SQLite, connection string cơ bản là
`Data Source=students.db`; dùng đường dẫn tuyệt đối nếu host yêu cầu và đảm bảo
thư mục database có quyền ghi, được lưu bền vững qua các lần deploy. Cấu hình
`AdminBootstrap__Email` (ví dụ `admin@humg.edu.vn`) và đặt một mật khẩu mạnh
`AdminBootstrap__Password` trước lần khởi động đầu tiên. Không commit mật khẩu
vào `appsettings.json`. Các lần khởi động sau không tự đổi mật khẩu admin đã
tồn tại. Thiết lập `ASPNETCORE_ENVIRONMENT=Production`; thêm thông số SMTP nếu
ứng dụng cần gửi email.

Workflow loại trừ `appsettings*.json`, `students.db*` và `.env` để không ghi đè
cấu hình/database sẵn có trên host. Vì vậy, hãy cấu hình connection string và
secrets bằng biến môi trường trên hosting. Trước lần deploy đầu tiên, sao lưu
và kiểm tra target FTP directory, nhất là nếu đã có lần deploy trước bằng
workflow khác; không trỏ vào thư mục chứa file ngoài ứng dụng.

## 4. Chạy và kiểm tra triển khai

1. Commit workflow và các thay đổi ứng dụng; push lên `main` hoặc `master`.
2. Mở tab **Actions**, chọn workflow **Build and deploy DemoMVC to RunASP.NET**
   và xem lần chạy mới nhất. Mở step thất bại để đọc log restore/build/publish
   hoặc lỗi xác thực/đường dẫn FTP.
3. Sau khi workflow thành công, truy cập website và kiểm tra trang chủ, đăng
   nhập, chức năng đọc/ghi dữ liệu và các tài nguyên tĩnh.
4. Nếu lỗi HTTP 500 hoặc ứng dụng không khởi động, kiểm tra log và cấu hình môi
   trường trong control panel hoặc liên hệ RunASP.NET support để lấy startup
   log. Không bật trang lỗi chi tiết công khai trên production.

## Xử lý nhanh lỗi phổ biến

- **FTP authentication/connection failed:** kiểm tra hostname, username,
  password, protocol và quyền ghi của tài khoản; ưu tiên FTPS.
- **Upload vào sai thư mục hoặc website vẫn hiện bản cũ:** xác nhận
  `RUNASP_FTP_SERVER_DIR` là application root và có dấu `/` cuối theo yêu cầu
  của action/host.
- **Lỗi runtime/framework:** xác nhận host hỗ trợ .NET 10; `setup-dotnet` chỉ
  cài SDK trên runner, không cài runtime lên hosting.
- **HTTP 500 hoặc lỗi khởi động:** kiểm tra startup log, biến môi trường,
  `ASPNETCORE_ENVIRONMENT` (thường là `Production`), connection string, quyền
  ghi SQLite và `AdminBootstrap__Password` khi tạo database mới.
- **Migration thất bại:** xem lỗi EF Core trong startup log, kiểm tra quyền truy
  cập database và sao lưu trước khi thử lại. Không xoá database production để
  xử lý lỗi migration.
- **Workflow không chạy:** xác nhận workflow nằm trên nhánh được push và nhánh
  là `main` hoặc `master`; kiểm tra tab Actions và cấu hình repository có cho
  phép Actions chạy hay không.
