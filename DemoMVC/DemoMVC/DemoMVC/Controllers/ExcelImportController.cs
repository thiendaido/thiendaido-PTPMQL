using System.Security.Claims;
using System.Xml;
using DemoMVC.Data;
using DemoMVC.Models;
using DemoMVC.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DemoMVC.Controllers;

[Authorize]
public sealed class ExcelImportController(
    ExcelImportService importService,
    PermissionCatalogService permissionCatalog,
    ILogger<ExcelImportController> logger) : Controller
{
    private const long MaximumUploadBytes = 5 * 1024 * 1024;
    private const string ExcelContentType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return Challenge();
        }

        var isAdmin = User.IsInRole(AppRoles.Admin);
        var model = new ExcelImportIndexViewModel
        {
            Tables = importService.GetImportableTables()
                .Select(table => new ExcelImportTableViewModel
                {
                    Key = table.Key,
                    DisplayName = table.DisplayName,
                    Columns = table.Columns
                })
                .ToArray(),
            CanPreview = isAdmin || await permissionCatalog.HasPermissionAsync(
                userId,
                "ExcelImport.Preview",
                cancellationToken),
            CanDownloadTemplate = isAdmin || await permissionCatalog.HasPermissionAsync(
                userId,
                "ExcelImport.Template",
                cancellationToken)
        };
        return View(model);
    }

    [HttpGet]
    public IActionResult Template(string table)
    {
        var definition = importService.GetImportableTables()
            .FirstOrDefault(candidate => candidate.Key == table);
        if (definition is null)
        {
            return NotFound();
        }

        var fileName = $"ExcelTemplate_{string.Join("_", definition.Key.Split(
            Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))}.xlsx";
        return File(importService.CreateTemplate(table), ExcelContentType, fileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaximumUploadBytes)]
    public async Task<IActionResult> Preview(
        string table,
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            return await ReturnIndexWithErrorAsync("Vui lòng chọn file Excel.");
        }

        if (file.Length > MaximumUploadBytes)
        {
            return await ReturnIndexWithErrorAsync("File tải lên không được vượt quá 5 MB.");
        }

        if (!string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return await ReturnIndexWithErrorAsync("Chỉ chấp nhận file có định dạng .xlsx.");
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return Challenge();
        }

        try
        {
            await using var stream = file.OpenReadStream();
            var preview = await importService.PreviewAsync(table, stream, userId, cancellationToken);
            var isAdmin = User.IsInRole(AppRoles.Admin);
            return View("Preview", new ExcelImportPreviewViewModel
            {
                PreviewToken = preview.Token,
                TableName = preview.TableName,
                Columns = preview.Columns,
                Rows = preview.Rows.Select(row => new ExcelImportRowViewModel
                {
                    RowNumber = row.RowNumber,
                    Values = row.Values,
                    Status = !row.IsValid
                        ? "Lỗi"
                        : row.DuplicateInFile
                            ? "Trùng trong file"
                            : row.AlreadyExists
                                ? "Đã tồn tại"
                                : "Hợp lệ",
                    Message = row.Message
                }).ToArray(),
                ValidCount = preview.ValidCount,
                ErrorCount = preview.ErrorCount,
                ExistingCount = preview.ExistingCount,
                DuplicateInFileCount = preview.DuplicateInFileCount,
                SupportsOverwrite = preview.SupportsOverwrite,
                CanAppend = isAdmin || await permissionCatalog.HasPermissionAsync(
                    userId,
                    "ExcelImport.CommitAppend",
                    cancellationToken),
                CanOverwrite = preview.SupportsOverwrite
                    && (isAdmin || await permissionCatalog.HasPermissionAsync(
                        userId,
                        "ExcelImport.CommitOverwrite",
                        cancellationToken))
            });
        }
        catch (InvalidDataException exception)
        {
            logger.LogWarning(exception, "Rejected an invalid Excel upload from {UserId}", userId);
            return await ReturnIndexWithErrorAsync(exception.Message);
        }
        catch (Exception exception) when (exception is ArgumentException or XmlException or FormatException)
        {
            logger.LogWarning(exception, "Could not parse an Excel upload from {UserId}", userId);
            return await ReturnIndexWithErrorAsync("File .xlsx bị hỏng hoặc không thể đọc.");
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CommitAppend(
        ExcelImportCommitViewModel input,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        return await CommitAsync(input.PreviewToken, ExcelImportMode.Append, cancellationToken);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CommitOverwrite(
        ExcelImportCommitViewModel input,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !input.ConfirmOverwrite)
        {
            return BadRequest("Bạn phải xác nhận rõ ràng cảnh báo ghi đè.");
        }

        return await CommitAsync(input.PreviewToken, ExcelImportMode.Overwrite, cancellationToken);
    }

    private async Task<IActionResult> CommitAsync(
        string token,
        ExcelImportMode mode,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return Challenge();
        }

        try
        {
            var result = await importService.ExecuteAsync(token, userId, mode, cancellationToken);
            return View("Result", new ExcelImportResultViewModel
            {
                TableName = result.TableName,
                Mode = result.Mode == ExcelImportMode.Append ? "Ghi bổ sung" : "Ghi đè theo khóa chính",
                Message = "Giao dịch đã hoàn tất và được commit.",
                AddedCount = result.AddedCount,
                UpdatedCount = result.UpdatedCount,
                SkippedCount = result.SkippedCount
            });
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Excel import could not be committed by {UserId}", userId);
            return await ReturnIndexWithErrorAsync(exception.Message);
        }
        catch (ExcelImportCommitException exception)
        {
            return View("Result", new ExcelImportResultViewModel
            {
                TableName = exception.TableName,
                Mode = mode == ExcelImportMode.Append ? "Ghi bổ sung" : "Ghi đè theo khóa chính",
                Message = "Cơ sở dữ liệu từ chối dữ liệu. Toàn bộ giao dịch đã rollback; xem log máy chủ để biết chi tiết.",
                FailedCount = exception.AffectedRows
            });
        }
    }

    private async Task<IActionResult> ReturnIndexWithErrorAsync(string message)
    {
        ModelState.AddModelError(string.Empty, message);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var isAdmin = User.IsInRole(AppRoles.Admin);
        return View("Index", new ExcelImportIndexViewModel
        {
            Tables = importService.GetImportableTables()
                .Select(table => new ExcelImportTableViewModel
                {
                    Key = table.Key,
                    DisplayName = table.DisplayName,
                    Columns = table.Columns
                })
                .ToArray(),
            CanPreview = isAdmin || (userId is not null && await permissionCatalog.HasPermissionAsync(
                userId,
                "ExcelImport.Preview")),
            CanDownloadTemplate = isAdmin || (userId is not null && await permissionCatalog.HasPermissionAsync(
                userId,
                "ExcelImport.Template"))
        });
    }
}
