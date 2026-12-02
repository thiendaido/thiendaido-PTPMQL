using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using ClosedXML.Excel;
using DemoMVC.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Memory;

namespace DemoMVC.Services;

public enum ExcelImportMode
{
    Append,
    Overwrite
}

public sealed record ExcelImportTable(
    string Key,
    string DisplayName,
    IReadOnlyList<string> Columns,
    bool SupportsOverwrite);

public sealed record ExcelImportRow(
    int RowNumber,
    IReadOnlyList<string> Values,
    bool IsValid,
    bool AlreadyExists,
    bool DuplicateInFile,
    string Message);

public sealed record ExcelImportPreview(
    string Token,
    string TableName,
    IReadOnlyList<string> Columns,
    IReadOnlyList<ExcelImportRow> Rows,
    bool SupportsOverwrite,
    int ValidCount,
    int ErrorCount,
    int ExistingCount,
    int DuplicateInFileCount);

public sealed record ExcelImportExecution(
    string TableName,
    ExcelImportMode Mode,
    int AddedCount,
    int UpdatedCount,
    int SkippedCount);

public sealed class ExcelImportCommitException(
    string tableName,
    int affectedRows,
    Exception innerException)
    : Exception("The database rejected the Excel import; the transaction was rolled back.", innerException)
{
    public string TableName { get; } = tableName;
    public int AffectedRows { get; } = affectedRows;
}

public sealed class ExcelImportService(
    ApplicationDbContext database,
    IMemoryCache cache,
    ILogger<ExcelImportService> logger)
{
    private const int MaximumDataRows = 5000;
    private const int MaximumUploadBytes = 5 * 1024 * 1024;
    private const long MaximumUncompressedWorkbookBytes = 50 * 1024 * 1024;
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(15);
    private const string PreviewCachePrefix = "excel-import-user:";

    public IReadOnlyList<ExcelImportTable> GetImportableTables() =>
        database.Model.GetEntityTypes()
            .Where(IsImportableEntity)
            .Select(entityType =>
            {
                var tableName = entityType.GetTableName()!;
                var schema = entityType.GetSchema();
                var key = string.IsNullOrWhiteSpace(schema) ? tableName : $"{schema}.{tableName}";
                var columns = GetImportProperties(entityType)
                    .Select(property => property.Name)
                    .ToArray();
                var primaryKey = entityType.FindPrimaryKey()!;
                return new ExcelImportTable(
                    key,
                    entityType.ClrType.Name,
                    columns,
                    primaryKey.Properties.All(keyProperty =>
                        columns.Contains(keyProperty.Name, StringComparer.Ordinal)));
            })
            .GroupBy(table => table.Key, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .OrderBy(table => table.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public byte[] CreateTemplate(string tableKey)
    {
        var entityType = FindEntityType(tableKey);
        var properties = GetImportProperties(entityType);

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add(entityType.ClrType.Name);
        for (var index = 0; index < properties.Count; index++)
        {
            var property = properties[index];
            var header = worksheet.Cell(1, index + 1);
            header.Value = property.Name;
            header.GetComment().AddText(BuildColumnHint(entityType, property));
        }

        if (properties.Count > 0)
        {
            var headerRange = worksheet.Range(1, 1, 1, properties.Count);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightBlue;
            headerRange.SetAutoFilter();
            worksheet.Columns(1, properties.Count).AdjustToContents();
        }

        worksheet.SheetView.FreezeRows(1);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    public async Task<ExcelImportPreview> PreviewAsync(
        string tableKey,
        Stream excelStream,
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        var entityType = FindEntityType(tableKey);
        var bytes = await ReadAndCheckWorkbookAsync(excelStream, cancellationToken);

        using var stream = new MemoryStream(bytes, writable: false);
        using var workbook = new XLWorkbook(stream);
        if (workbook.Worksheets.Count != 1)
        {
            throw new InvalidDataException("File Excel phải có đúng một trang tính dữ liệu.");
        }

        var worksheet = workbook.Worksheet(1);
        var properties = GetImportProperties(entityType);
        if (properties.Count == 0)
        {
            throw new InvalidDataException("Bảng được chọn không có cột nào được phép nhập.");
        }

        var lastHeaderColumn = worksheet.Row(1).LastCellUsed()?.Address.ColumnNumber ?? 0;
        if (lastHeaderColumn != properties.Count)
        {
            throw new InvalidDataException("Cấu trúc cột không khớp với file mẫu của bảng đã chọn.");
        }

        var propertyByName = properties.ToDictionary(property => property.Name, StringComparer.Ordinal);
        var columnProperties = new List<IProperty>(properties.Count);
        var seenHeaders = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < lastHeaderColumn; index++)
        {
            var headerName = worksheet.Cell(1, index + 1).GetString().Trim();
            if (!seenHeaders.Add(headerName) || !propertyByName.TryGetValue(headerName, out var property))
            {
                throw new InvalidDataException(
                    $"Tên cột '{headerName}' bị trùng hoặc không hợp lệ. Hãy dùng đủ các cột từ file mẫu.");
            }

            columnProperties.Add(property);
        }

        if (columnProperties.Count != properties.Count)
        {
            throw new InvalidDataException("File phải có đủ các cột theo file mẫu.");
        }

        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
        if (lastRow - 1 > MaximumDataRows)
        {
            throw new InvalidDataException($"File vượt quá giới hạn {MaximumDataRows} dòng dữ liệu.");
        }

        var primaryKey = entityType.FindPrimaryKey()
            ?? throw new InvalidDataException("Bảng không có khóa chính và không thể nhập an toàn.");
        var existingRecords = await LoadEntityObjectsAsync(database, entityType.ClrType, noTracking: true);
        var existingKeys = existingRecords
            .Select(record => MakeKey(primaryKey.Properties, record))
            .Where(key => key is not null)
            .ToHashSet(StringComparer.Ordinal);
        var foreignKeyRecords = await LoadForeignKeyRecordsAsync(entityType, cancellationToken);

        var parsedRows = new List<CachedRow>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var resultRows = new List<ExcelImportRow>();
        for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cells = Enumerable.Range(1, columnProperties.Count)
                .Select(column => worksheet.Cell(rowNumber, column))
                .ToArray();
            if (cells.All(cell => cell.IsEmpty()))
            {
                continue;
            }

            var entity = Activator.CreateInstance(entityType.ClrType)
                ?? throw new InvalidDataException($"Không thể khởi tạo entity {entityType.ClrType.Name}.");
            var values = new List<string>(cells.Length);
            var errors = new List<string>();
            for (var columnIndex = 0; columnIndex < columnProperties.Count; columnIndex++)
            {
                var property = columnProperties[columnIndex];
                var cell = cells[columnIndex];
                values.Add(cell.GetString());
                if (!TryReadValue(cell, property.ClrType, out var value, out var parseError))
                {
                    errors.Add($"{property.Name}: {parseError}");
                    continue;
                }

                property.PropertyInfo!.SetValue(entity, value);
                ValidateProperty(property, entity, value, errors);
            }

            ValidateEntity(entity, errors);
            ValidateForeignKeys(entityType, entity, foreignKeyRecords, errors);
            var key = MakeKey(primaryKey.Properties, entity);
            var duplicateInFile = key is not null && !seenKeys.Add(key);
            var alreadyExists = key is not null && existingKeys.Contains(key);
            if (duplicateInFile)
            {
                errors.Add("Khóa chính bị trùng với một dòng khác trong file.");
            }

            var isValid = errors.Count == 0;
            var message = isValid
                ? (alreadyExists ? "Đã tồn tại trong cơ sở dữ liệu." : "Hợp lệ.")
                : string.Join(" ", errors);
            parsedRows.Add(new CachedRow(rowNumber, entity, isValid, alreadyExists, duplicateInFile, message));
            resultRows.Add(new ExcelImportRow(
                rowNumber,
                values,
                isValid,
                alreadyExists,
                duplicateInFile,
                message));
        }

        if (parsedRows.Count == 0)
        {
            throw new InvalidDataException("File không có dòng dữ liệu.");
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var cachedPreview = new CachedPreview(
            ownerUserId,
            entityType.Name,
            entityType.ClrType.Name,
            properties,
            parsedRows);
        cachedPreview = cachedPreview with { Token = token };
        cache.Set(PreviewCachePrefix + ownerUserId, cachedPreview, PreviewLifetime);

        return new ExcelImportPreview(
            token,
            entityType.ClrType.Name,
            columnProperties.Select(property => property.Name).ToArray(),
            resultRows,
            GetImportableTables().Single(table => table.Key == tableKey).SupportsOverwrite,
            parsedRows.Count(row => row.IsValid),
            parsedRows.Count(row => !row.IsValid),
            parsedRows.Count(row => row.AlreadyExists),
            parsedRows.Count(row => row.DuplicateInFile));
    }

    public async Task<ExcelImportExecution> ExecuteAsync(
        string token,
        string ownerUserId,
        ExcelImportMode mode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token)
            || !cache.TryGetValue(PreviewCachePrefix + ownerUserId, out CachedPreview? preview)
            || preview is null
            || !string.Equals(preview.OwnerUserId, ownerUserId, StringComparison.Ordinal)
            || !FixedTimeTokenEquals(preview.Token, token))
        {
            throw new InvalidOperationException("Bản xem trước đã hết hạn hoặc không thuộc phiên đăng nhập hiện tại.");
        }

        var entityType = database.Model.FindEntityType(preview.EntityTypeName)
            ?? throw new InvalidOperationException("Không tìm thấy bảng đã xem trước trong mô hình dữ liệu.");
        var primaryKey = entityType.FindPrimaryKey()
            ?? throw new InvalidOperationException("Bảng đã chọn không còn khóa chính.");
        if (mode == ExcelImportMode.Overwrite
            && !primaryKey.Properties.All(keyProperty =>
                preview.Properties.Any(property => property.Name == keyProperty.Name)))
        {
            throw new InvalidOperationException("Không thể ghi đè bảng có khóa chính do cơ sở dữ liệu tự sinh.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        var added = 0;
        var updated = 0;
        var skipped = 0;
        try
        {
            var currentRecords = await LoadEntityObjectsAsync(
                database,
                entityType.ClrType,
                noTracking: false,
                cancellationToken);
            var existingByKey = currentRecords
                .Select(record => (Record: record, Key: MakeKey(primaryKey.Properties, record)))
                .Where(item => item.Key is not null)
                .ToDictionary(item => item.Key!, item => item.Record, StringComparer.Ordinal);
            foreach (var row in preview.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!row.IsValid || row.DuplicateInFile)
                {
                    skipped++;
                    continue;
                }

                var key = MakeKey(primaryKey.Properties, row.Entity);
                if (key is not null && existingByKey.TryGetValue(key, out var existing))
                {
                    if (mode == ExcelImportMode.Append)
                    {
                        skipped++;
                        continue;
                    }

                    foreach (var property in preview.Properties)
                    {
                        property.PropertyInfo!.SetValue(
                            existing,
                            property.PropertyInfo.GetValue(row.Entity));
                    }

                    updated++;
                    continue;
                }

                database.Entry(row.Entity).State = EntityState.Added;
                if (key is not null)
                {
                    existingByKey[key] = row.Entity;
                }

                added++;
            }

            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            cache.Remove(PreviewCachePrefix + ownerUserId);

            logger.LogInformation(
                "Excel import completed by {UserId} for {Table}: mode={Mode}, added={Added}, updated={Updated}, skipped={Skipped}",
                ownerUserId,
                preview.TableDisplayName,
                mode,
                added,
                updated,
                skipped);
            return new ExcelImportExecution(preview.TableDisplayName, mode, added, updated, skipped);
        }
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();
            logger.LogError(
                exception,
                "Excel import rolled back for user {UserId} on table {Table}",
                ownerUserId,
                preview.TableDisplayName);
            throw new ExcelImportCommitException(
                preview.TableDisplayName,
                added + updated,
                exception);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();
            logger.LogError(
                exception,
                "Excel import rolled back for user {UserId} on table {Table}",
                ownerUserId,
                preview.TableDisplayName);
            throw;
        }
    }

    private IEntityType FindEntityType(string tableKey)
    {
        var entityType = GetImportableTables()
            .FirstOrDefault(table => string.Equals(table.Key, tableKey, StringComparison.Ordinal));
        if (entityType is null)
        {
            throw new InvalidDataException("Bảng đích không tồn tại hoặc không được phép nhập.");
        }

        return database.Model.GetEntityTypes()
            .Single(candidate =>
            {
                var tableName = candidate.GetTableName();
                var schema = candidate.GetSchema();
                var candidateKey = string.IsNullOrWhiteSpace(schema)
                    ? tableName
                    : $"{schema}.{tableName}";
                return string.Equals(candidateKey, entityType.Key, StringComparison.Ordinal)
                    && IsImportableEntity(candidate);
            });
    }

    private static bool IsImportableEntity(IEntityType entityType)
    {
        var tableName = entityType.GetTableName();
        var clrType = entityType.ClrType;
        if (string.IsNullOrWhiteSpace(tableName)
            || tableName.StartsWith("AspNet", StringComparison.OrdinalIgnoreCase)
            || entityType.IsOwned()
            || entityType.FindPrimaryKey() is null
            || entityType.FindPrimaryKey()!.Properties.Any(property => property.PropertyInfo is null)
            || entityType.GetForeignKeys()
                .SelectMany(foreignKey => foreignKey.Properties)
                .Any(property => property.IsShadowProperty() || property.PropertyInfo is null)
            || clrType.IsAbstract
            || clrType.IsGenericTypeDefinition
            || clrType.Name.StartsWith("Identity", StringComparison.OrdinalIgnoreCase)
            || clrType.Name is "PermissionDefinition" or "RolePermission")
        {
            return false;
        }

        for (var baseType = clrType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.Name.StartsWith("Identity", StringComparison.OrdinalIgnoreCase)
                || baseType.Namespace?.StartsWith(
                    "Microsoft.AspNetCore.Identity",
                    StringComparison.Ordinal) == true)
            {
                return false;
            }
        }

        return true;
    }

    private static List<IProperty> GetImportProperties(IEntityType entityType) =>
        entityType.GetProperties()
            .Where(property =>
                !property.IsShadowProperty()
                && property.PropertyInfo is not null
                && !property.IsConcurrencyToken
                && property.ValueGenerated == ValueGenerated.Never)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToList();

    private async Task<byte[]> ReadAndCheckWorkbookAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + bytesRead > MaximumUploadBytes)
            {
                throw new InvalidDataException("File tải lên không được vượt quá 5 MB.");
            }

            await memory.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
        }

        var bytes = memory.ToArray();
        if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B)
        {
            throw new InvalidDataException("Tệp tải lên không phải file .xlsx hợp lệ.");
        }

        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > 2000
                || archive.Entries.Sum(entry => entry.Length) > MaximumUncompressedWorkbookBytes
                || !archive.Entries.Any(entry => entry.FullName == "[Content_Types].xml")
                || !archive.Entries.Any(entry => entry.FullName == "xl/workbook.xml"))
            {
                throw new InvalidDataException("Cấu trúc hoặc kích thước giải nén của file Excel không hợp lệ.");
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (IOException exception)
        {
            throw new InvalidDataException("Không thể đọc cấu trúc file .xlsx.", exception);
        }

        return bytes;
    }

    private async Task<Dictionary<IForeignKey, List<object>>> LoadForeignKeyRecordsAsync(
        IEntityType entityType,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<IForeignKey, List<object>>();
        foreach (var foreignKey in entityType.GetForeignKeys())
        {
            var principalType = foreignKey.PrincipalEntityType;
            var records = await LoadEntityObjectsAsync(
                database,
                principalType.ClrType,
                noTracking: true,
                cancellationToken);
            result.Add(foreignKey, records);
        }

        return result;
    }

    private static void ValidateForeignKeys(
        IEntityType entityType,
        object entity,
        IReadOnlyDictionary<IForeignKey, List<object>> foreignKeyRecords,
        ICollection<string> errors)
    {
        foreach (var foreignKey in entityType.GetForeignKeys())
        {
            var values = foreignKey.Properties
                .Select(property => property.PropertyInfo?.GetValue(entity))
                .ToArray();
            if (values.All(value => value is null))
            {
                continue;
            }

            if (values.Any(value => value is null))
            {
                errors.Add($"Khóa ngoại {string.Join(", ", foreignKey.Properties.Select(property => property.Name))} chưa đầy đủ.");
                continue;
            }

            var principalKeys = foreignKey.PrincipalKey.Properties;
            var exists = foreignKeyRecords[foreignKey].Any(record =>
                principalKeys.Select((property, index) => property.PropertyInfo?.GetValue(record))
                    .SequenceEqual(values));
            if (!exists)
            {
                errors.Add($"Giá trị khóa ngoại {string.Join(", ", foreignKey.Properties.Select(property => property.Name))} không tồn tại.");
            }
        }
    }

    private static void ValidateProperty(
        IProperty property,
        object entity,
        object? value,
        ICollection<string> errors)
    {
        if (!property.IsNullable && value is null)
        {
            errors.Add($"{property.Name} là trường bắt buộc.");
            return;
        }

        if (property.PropertyInfo is null)
        {
            return;
        }

        var validationResults = new List<ValidationResult>();
        var context = new ValidationContext(entity) { MemberName = property.Name };
        if (!Validator.TryValidateProperty(value, context, validationResults))
        {
            foreach (var result in validationResults)
            {
                errors.Add($"{property.Name}: {result.ErrorMessage ?? "Giá trị không hợp lệ."}");
            }
        }
    }

    private static void ValidateEntity(object entity, ICollection<string> errors)
    {
        if (entity is not IValidatableObject validatable)
        {
            return;
        }

        var validationContext = new ValidationContext(entity);
        foreach (var result in validatable.Validate(validationContext))
        {
            errors.Add(result.ErrorMessage ?? "Dữ liệu không hợp lệ.");
        }
    }

    private static bool TryReadValue(
        IXLCell cell,
        Type propertyType,
        out object? value,
        out string error)
    {
        var targetType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        var text = cell.GetString().Trim();
        if (cell.IsEmpty() || text.Length == 0)
        {
            value = null;
            error = string.Empty;
            return true;
        }

        try
        {
            if (targetType == typeof(string))
            {
                value = text;
            }
            else if (targetType == typeof(DateTime))
            {
                if (!cell.TryGetValue<DateTime>(out var date)
                    && !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    throw new FormatException("Ngày phải ở dạng yyyy-MM-dd hoặc ô ngày Excel.");
                }

                value = date;
            }
            else if (targetType == typeof(DateOnly))
            {
                if (!DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    throw new FormatException("Ngày phải ở dạng yyyy-MM-dd.");
                }

                value = date;
            }
            else if (targetType == typeof(TimeOnly))
            {
                if (!TimeOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                {
                    throw new FormatException("Giờ không hợp lệ.");
                }

                value = time;
            }
            else if (targetType == typeof(Guid))
            {
                value = Guid.Parse(text);
            }
            else if (targetType == typeof(bool))
            {
                value = bool.Parse(text);
            }
            else if (targetType.IsEnum)
            {
                value = Enum.Parse(targetType, text, ignoreCase: true);
            }
            else if (targetType == typeof(TimeSpan))
            {
                value = TimeSpan.Parse(text, CultureInfo.InvariantCulture);
            }
            else
            {
                var input = cell.TryGetValue<double>(out var numericValue)
                    ? numericValue.ToString("R", CultureInfo.InvariantCulture)
                    : text;
                value = Convert.ChangeType(input, targetType, CultureInfo.InvariantCulture);
            }

            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException
                                          or OverflowException or ArgumentException)
        {
            value = null;
            error = $"không chuyển đổi được sang {GetFriendlyTypeName(propertyType)}.";
            return false;
        }
    }

    private static string? MakeKey(IReadOnlyList<IProperty> keyProperties, object entity)
    {
        if (keyProperties.Any(property => property.ValueGenerated != ValueGenerated.Never))
        {
            return null;
        }

        var values = keyProperties
            .Select(property => property.PropertyInfo?.GetValue(entity))
            .ToArray();
        if (values.Any(value => value is null))
        {
            return null;
        }

        return string.Join("|", values.Select(value =>
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            return $"{text.Length}:{text}";
        }));
    }

    private static Task<List<object>> LoadEntityObjectsAsync(
        ApplicationDbContext context,
        Type entityType,
        bool noTracking,
        CancellationToken cancellationToken = default)
    {
        var method = typeof(ExcelImportService)
            .GetMethod(nameof(LoadEntityObjectsGenericAsync), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(entityType);
        return (Task<List<object>>)method.Invoke(null, [context, noTracking, cancellationToken])!;
    }

    private static async Task<List<object>> LoadEntityObjectsGenericAsync<TEntity>(
        ApplicationDbContext context,
        bool noTracking,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        var query = context.Set<TEntity>().AsQueryable();
        if (noTracking)
        {
            query = query.AsNoTracking();
        }

        var entities = await query.ToListAsync(cancellationToken);
        return entities.Cast<object>().ToList();
    }

    private static string GetFriendlyTypeName(Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        return target.Name switch
        {
            nameof(String) => "text",
            nameof(Int32) => "số nguyên",
            nameof(Int64) => "số nguyên",
            nameof(Decimal) => "số thập phân",
            nameof(DateTime) or nameof(DateOnly) => "ngày",
            nameof(Boolean) => "boolean",
            _ => target.Name
        };
    }

    private static string BuildColumnHint(IEntityType entityType, IProperty property)
    {
        var displayName = property.PropertyInfo?.GetCustomAttribute<DisplayAttribute>()?.GetName()
            ?? property.Name;
        var details = new List<string>
        {
            displayName,
            GetFriendlyTypeName(property.ClrType)
        };
        var pattern = property.PropertyInfo?.GetCustomAttribute<RegularExpressionAttribute>()?.Pattern;
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            details.Add($"Giá trị theo mẫu: {pattern}");
        }

        foreach (var foreignKey in entityType.GetForeignKeys()
                     .Where(foreignKey => foreignKey.Properties.Contains(property)))
        {
            details.Add(
                $"Khóa ngoại tới {foreignKey.PrincipalEntityType.ClrType.Name}."
                + string.Join(", ", foreignKey.PrincipalKey.Properties.Select(key => key.Name)));
        }

        return string.Join(" | ", details);
    }

    private static bool FixedTimeTokenEquals(string expected, string provided)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private sealed record CachedPreview(
        string OwnerUserId,
        string EntityTypeName,
        string TableDisplayName,
        IReadOnlyList<IProperty> Properties,
        IReadOnlyList<CachedRow> Rows,
        string Token = "");

    private sealed record CachedRow(
        int RowNumber,
        object Entity,
        bool IsValid,
        bool AlreadyExists,
        bool DuplicateInFile,
        string Message);
}
