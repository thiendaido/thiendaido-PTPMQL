using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace DemoMVC.Models;

public sealed class ExcelImportIndexViewModel
{
    public required IReadOnlyList<ExcelImportTableViewModel> Tables { get; init; }
    public bool CanPreview { get; init; }
    public bool CanDownloadTemplate { get; init; }
}

public sealed class ExcelImportTableViewModel
{
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public required IReadOnlyList<string> Columns { get; init; }
}

public sealed class ExcelImportPreviewViewModel
{
    public required string PreviewToken { get; init; }
    public required string TableName { get; init; }
    public required IReadOnlyList<string> Columns { get; init; }
    public required IReadOnlyList<ExcelImportRowViewModel> Rows { get; init; }
    public int ValidCount { get; init; }
    public int ErrorCount { get; init; }
    public int ExistingCount { get; init; }
    public int DuplicateInFileCount { get; init; }
    public bool SupportsOverwrite { get; init; }
    public bool CanAppend { get; init; }
    public bool CanOverwrite { get; init; }
}

public sealed class ExcelImportRowViewModel
{
    public int RowNumber { get; init; }
    public required IReadOnlyList<string> Values { get; init; }
    public required string Status { get; init; }
    public required string Message { get; init; }
}

public sealed class ExcelImportCommitViewModel
{
    [Required]
    public required string PreviewToken { get; init; }

    public bool ConfirmOverwrite { get; init; }
}

public sealed class ExcelImportResultViewModel
{
    public required string TableName { get; init; }
    public required string Mode { get; init; }
    public required string Message { get; init; }
    public int AddedCount { get; init; }
    public int UpdatedCount { get; init; }
    public int SkippedCount { get; init; }
    public int FailedCount { get; init; }
}
