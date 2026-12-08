using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Products.Enums;
using Microsoft.EntityFrameworkCore;
using ValidationException = AgriSage.Application.Common.Exceptions.ValidationException;

namespace AgriSage.Application.Features.GoodsReceipts.Import;

// Goods receipt import from the AgriSage Excel template (task F4.3, design §22 "Excel workflow"): template → upload →
// preview (every row checked, nothing saved) → import (one DRAFT receipt, all rows or nothing) → normal edit/confirm.
// Rows are checked with the same ReceiptItemRules as manual entry; the draft is created by GoodsReceiptService.
public sealed class GoodsReceiptImportService(
    IAgriSageDbContext context,
    IRowLockService locks,
    IDateTimeProvider clock,
    IReceiptSpreadsheet spreadsheet,
    GoodsReceiptService receipts,
    ICurrentUserService? currentUser = null, IPermissionEvaluator? permissions = null, AuditTrail? audit = null) : IGoodsReceiptImportService
{
    private const int MaxTemplateProducts = 5000;

    public async Task<DownloadFile> GetTemplateAsync(CancellationToken cancellationToken, Guid? purchasePlanId = null, Guid? supplierId = null, ReceiptTemplateFields? fields = null, Guid? replacementReturnId = null)
    {
        if (purchasePlanId.HasValue && permissions is not null && !await permissions.HasAsync("REPLENISHMENT.READ", cancellationToken))
            throw new ForbiddenException("You do not have permission to read purchase plans.");
        await using var snapshot = await context.BeginSnapshotReadAsync(cancellationToken);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var rows = await context.StoreProducts.AsNoTracking()
            .Where(sp => sp.StoreId == storeId && sp.IsActive && sp.Product.Status != ProductStatus.Discontinued)
            .SelectMany(sp => sp.Product.Packagings
                .Where(p => p.IsPurchaseUnit && p.Status == PackagingStatus.Active)
                .Select(p => new
                {
                    Sku = sp.StoreSku ?? sp.Product.Sku,
                    ProductName = sp.Product.Name,
                    Packaging = p.PackagingName ?? p.Unit.Name,
                    p.Barcode,
                    p.ConversionToBase,
                    BaseUnit = sp.Product.Packagings.Where(b => b.IsBaseUnit).Select(b => b.Unit.Name).FirstOrDefault(),
                    sp.Product.RequiresLotTracking,
                    sp.Product.RequiresExpiryDate
                }))
            .OrderBy(r => r.Sku).ThenBy(r => r.ConversionToBase)
            .Take(MaxTemplateProducts)
            .ToListAsync(cancellationToken);

        var products = rows.Select(r => new ReceiptTemplateProduct(
            r.Sku, r.ProductName, r.Packaging, r.Barcode, r.ConversionToBase, r.BaseUnit ?? "",
            r.RequiresLotTracking, r.RequiresExpiryDate)).ToList();

        ReceiptTemplateHeader? header = null;
        if (replacementReturnId is { } returnId)
        {
            var replacement = await ReplacementAsync(returnId, storeId, cancellationToken);
            if (replacement.Resolution != "REPLACEMENT" || replacement.Lines.All(line => line.RemainingBaseQuantity == 0))
                throw FileError("Yêu cầu không còn số lượng cần giao bù.");
            var itemIds = replacement.Lines.Select(line => line.ReceiptItemId).ToArray();
            var originals = await context.GoodsReceiptItems.AsNoTracking().Where(item => itemIds.Contains(item.Id))
                .Include(item => item.StoreProduct).ThenInclude(product => product.Product)
                .Include(item => item.ProductPackaging).ThenInclude(pack => pack.Unit).ToListAsync(cancellationToken);
            var lines = originals.GroupBy(item => new {item.StoreProductId, item.ProductPackagingId}).Select(group =>
            {
                var first = group.First();
                var demand = replacement.Lines.Where(line => group.Any(item => item.Id == line.ReceiptItemId)).ToArray();
                var conversion = first.ProductPackaging.ConversionToBase;
                return new ReceiptTemplatePlanLine(first.StoreProduct.StoreSku ?? first.StoreProduct.Product.Sku,
                    first.ProductPackaging.PackagingName ?? first.ProductPackaging.Unit.Name,
                    demand.Sum(line => (decimal)line.RequestedBaseQuantity) / conversion,
                    demand.Sum(line => (decimal)line.DeliveredBaseQuantity) / conversion,
                    demand.Sum(line => (decimal)line.RemainingBaseQuantity) / conversion, first.StoreProduct.Product.Name, first.PurchaseUnitCost);
            }).Where(line => line.Remaining > 0).ToArray();
            header = new(await SupplierNameAsync(replacement.SupplierId), PlanLines: lines,
                Fields: new(Note: $"Giao bù {replacement.ReturnNumber} · Phiếu nhập gốc {replacement.ReceiptNumber}"),
                ExpectedOn: replacement.ExpectedOn, ReplacementReturnId: returnId,
                ReplacementReturnNumber: replacement.ReturnNumber, OriginalReceiptNumber: replacement.ReceiptNumber);
        }
        else if (purchasePlanId is { } id)
        {
            var ownerSupplier = await context.PurchasePlans.AsNoTracking().Where(plan => plan.Id == id && plan.StoreId == storeId)
                .Select(plan => (Guid?)plan.SupplierId).SingleOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("Purchase plan", id);
            var plan = await PurchasePlanService.ForReceivingAsync(context, storeId, supplierId ?? ownerSupplier, id, cancellationToken);
            var planLines = await (from line in context.PurchasePlanLines.AsNoTracking()
                                   join product in context.StoreProducts.IgnoreQueryFilters() on line.StoreProductId equals product.Id
                                   join packaging in context.ProductPackagings.IgnoreQueryFilters() on line.ProductPackagingId equals packaging.Id
                                   where line.PurchasePlanId == id && line.ReceivedBaseQuantity < line.OrderedBaseQuantity
                                   orderby product.Product.Name, line.Id
                                   select new ReceiptTemplatePlanLine(product.StoreSku ?? product.Product.Sku,
                                       packaging.PackagingName ?? packaging.Unit.Name, line.PurchaseQuantity,
                                       (decimal)line.ReceivedBaseQuantity / line.ConversionToBase,
                                       (decimal)(line.OrderedBaseQuantity - line.ReceivedBaseQuantity) / line.ConversionToBase, product.Product.Name, line.EstimatedUnitCost))
                .ToListAsync(cancellationToken);
            header = new(await SupplierNameAsync(plan.SupplierId), plan.PlanNumber, planLines,
                Fields: new(Note: plan.Note), OrderedOn: plan.OrderedAt.HasValue ? BusinessCalendar.Today(plan.OrderedAt.Value) : null, ExpectedOn: plan.ExpectedOn);
        }
        else if (supplierId is { } supplier)
        {
            header = new(await SupplierNameAsync(supplier));
        }

        async Task<string> SupplierNameAsync(Guid id)
        {
            await receipts.EnsureSupplierUsableAsync(storeId, id, cancellationToken);
            return await context.Suppliers.AsNoTracking().Where(supplier => supplier.Id == id)
                .Select(supplier => supplier.Name).SingleAsync(cancellationToken);
        }

        var storeName = await context.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => s.Name).SingleAsync(cancellationToken);
        await snapshot.CommitAsync(cancellationToken);
        return new DownloadFile(
            spreadsheet.CreateTemplate(products, (header ?? new ReceiptTemplateHeader(null)) with { Fields = fields ?? header?.Fields, StoreName = storeName }),
            header?.ReplacementReturnNumber is { } returnNumber ? $"Giao-bu-{returnNumber}.xlsx" : header?.PlanNumber is { } number ? $"AgriSage-{number}.xlsx" : ReceiptImportRules.TemplateFileName,
            ReceiptImportRules.ContentType);
    }

    public async Task<ReceiptImportPreviewResponse> PreviewAsync(
        ReceiptImportRequest request, ReceiptImportFile? file, CancellationToken cancellationToken)
    {
        var (sheetRows, fields) = await ReadAsync(file, cancellationToken);
        request = ApplyFields(request, fields);
        await using var snapshot = await context.BeginSnapshotReadAsync(cancellationToken);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        request = await ResolveIdentityAsync(request, fields, storeId, cancellationToken);
        await new ReceiptImportRequestValidator().ValidateForImportAsync(request, cancellationToken);
        var duplicateDelivery = await ReceiptImportDeliveryChecks.FindDeliveryAsync(context, storeId, request.SupplierId,
            request.SupplierDeliveryReference, cancellationToken);
        var plan = request.PurchasePlanId is { } planId
            ? await PurchasePlanService.ForReceivingAsync(context, storeId, request.SupplierId, planId, cancellationToken, existingReceipt: duplicateDelivery is not null)
            : null;
        var rows = await AnalyseAsync(request, sheetRows, storeId, cancellationToken);
        var valid = rows.Where(row => row.Item is not null).ToList();
        var reasons = ReceiptApprovalRules.Classify(plan, valid.Select(row => new ReceiptApprovalLine(
            row.Item!.StoreProductId, (row.Item.ReceivedQuantity - row.Item.RejectedQuantity) * row.Conversion, row.Item.PurchaseUnitCost, row.Conversion)).ToList(),
            currentUser?.Role == "STORE_OWNER");
        var direct = currentUser?.Role is ("STORE_OWNER" or "SALES_STAFF") &&
            (permissions is null || await permissions.HasAsync("GOODS_RECEIPTS.CONFIRM", cancellationToken));
        var reasonsByRow = valid.Select((row, index) => (row.Row.RowNumber,
            Reasons: reasons[index].Count == 0 && !direct ? (IReadOnlyList<string>)["DIRECT_CONFIRM_NOT_PERMITTED"] : reasons[index]))
            .ToDictionary(entry => entry.RowNumber, entry => entry.Reasons);
        var similar = string.IsNullOrWhiteSpace(request.SupplierDeliveryReference) && valid.Count == rows.Count
            ? await ReceiptImportDeliveryChecks.FindSimilarAsync(context, storeId, request, valid.Select(row => row.Item!).ToList(), cancellationToken)
            : null;

        var supplierName = await context.Suppliers.AsNoTracking().Where(s => s.Id == request.SupplierId && s.StoreId == storeId)
            .Select(s => s.Name).SingleAsync(cancellationToken);
        var replacementInfo = request.ReplacementReturnId is { } returnId ? await ReplacementAsync(returnId, storeId, cancellationToken) : null;
        await snapshot.CommitAsync(cancellationToken);
        return new ReceiptImportPreviewResponse(
            ReceiptImportValues.FileName(file!.FileName), rows.Count, valid.Count,
            valid.Sum(r => r.Row.LineTotalAmount ?? 0m), rows.Select(r => r.Row with { ApprovalReasons = reasonsByRow.GetValueOrDefault(r.Row.RowNumber) ?? [] }).ToList(), duplicateDelivery?.ReceiptNumber, request, supplierName, plan?.PlanNumber,
            replacementInfo?.ReturnNumber, replacementInfo?.ReceiptNumber, duplicateDelivery, similar);
    }

    public async Task<GoodsReceiptResponse> ImportAsync(
        ReceiptImportRequest request, ReceiptImportFile? file, CancellationToken cancellationToken)
    {
        var (sheetRows, fields) = await ReadAsync(file, cancellationToken);
        request = ApplyFields(request, fields);
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        await locks.LockStoreAsync(storeId, cancellationToken);
        if (request.IdempotencyKey is not { } key || key == Guid.Empty)
            throw new ValidationException(new Dictionary<string, string[]> {
                ["idempotencyKey"] = ["Cần khóa UUID riêng cho mỗi phiên lập phiếu nhập hàng."] });
        var actorId = currentUser?.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        // Replay before resolving current plan/replacement state: a retry remains valid after posting.
        var replay = new InventoryWriteReplay<object>(context, storeId, actorId, "GOODS_RECEIPT_IMPORT", key,
            new { Request = request, Fields = fields, Rows = sheetRows.Select(row => row with { RowNumber = 0 }) });
        if (await replay.FindAsync(cancellationToken) is { } previous)
        {
            var existing = await receipts.GetAsync(previous.ResultId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return existing;
        }
        request = await ResolveIdentityAsync(request, fields, storeId, cancellationToken);
        await new ReceiptImportRequestValidator().ValidateForImportAsync(request, cancellationToken);
        var deliveryReference = Texts.Clean(request.SupplierDeliveryReference);

        var rows = await AnalyseAsync(request, sheetRows, storeId, cancellationToken);
        var invalid = rows.Where(r => r.Row.Errors.Count > 0).ToList();
        if (invalid.Count > 0)
        {
            throw new BusinessRuleException(
                $"{invalid.Count} of {rows.Count} rows are invalid; nothing was imported. Fix the file and upload it again.",
                invalid.ToDictionary(
                    r => $"row {r.Row.RowNumber}",
                    r => r.Row.Errors.Select(e => $"{e.Column}: {e.Message}").ToArray()));
        }

        if (await ReceiptImportDeliveryChecks.FindDeliveryAsync(context, storeId, request.SupplierId, deliveryReference, cancellationToken) is { } duplicate)
            throw new ConflictException($"Chứng từ giao hàng đã được sử dụng trên phiếu {duplicate.ReceiptNumber}. Cập nhật chứng từ cho đợt giao mới.");
        ReceiptImportPreviousReceipt? similar = null;
        if (deliveryReference is null)
        {
            if (!request.ConfirmNewDelivery)
                throw ImportFieldError("confirmNewDelivery", "Xác nhận đây là đợt giao hàng mới khi không có chứng từ giao hàng.");
            similar = await ReceiptImportDeliveryChecks.FindSimilarAsync(context, storeId, request, rows.Select(r => r.Item!).ToList(), cancellationToken);
            if (similar is not null && Texts.Clean(request.NewDeliveryReason) is null)
                throw ImportFieldError("newDeliveryReason", $"Nội dung hàng trùng phiếu {similar.ReceiptNumber}. Ghi lý do xác nhận đợt giao mới.");
        }

        var draft = new CreateGoodsReceiptRequest(
            request.SupplierId, request.ReceivedAt, request.SupplierInvoiceNumber, request.SupplierInvoiceDate, request.Note,
            rows.Select(r => r.Item!).ToList(), SupplierDeliveryReference: deliveryReference, PurchasePlanId: request.PurchasePlanId);

        var receiptId = AgriSage.Domain.Common.TimeOrderedId.New();
        // CreateAsync saves this marker and receipt inside the same owning import transaction.
        replay.Record(receiptId, clock.UtcNow);
        if (audit is null) throw new BusinessRuleException("Không thể ghi nhật ký xác nhận đợt giao hàng.");
        audit.Record("GOODS_RECEIPT_EXCEL_DELIVERY", "GOODS_RECEIPT", receiptId, storeId,
            newValues: new { request.IdempotencyKey, SupplierDeliveryReference = deliveryReference, request.ConfirmNewDelivery,
                SimilarReceiptId = similar?.Id }, reason: Texts.Clean(request.NewDeliveryReason));
        var created = await receipts.CreateAsync(draft, GoodsReceiptSourceType.ExcelTemplate,
            ReceiptImportValues.FileName(file!.FileName), cancellationToken, receiptId);
        if (request.ReplacementReturnId is { } returnId)
        {
            var replacement = await ReplacementAsync(returnId, storeId, cancellationToken);
            if (audit is null) throw FileError("Không thể lưu liên kết giao bù.");
            audit.Record("REPLACEMENT_RECEIPT_CREATED", "GOODS_RECEIPT", created.Id, storeId,
                newValues: new ReplacementReceiptOrigin(returnId, replacement.ReceiptId, replacement.ReceiptNumber));
            await context.SaveChangesAsync(cancellationToken);
            created = await receipts.GetAsync(created.Id, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    private async Task<ReceiptImportRequest> ResolveIdentityAsync(ReceiptImportRequest request, ReceiptTemplateFields? fields,
        Guid storeId, CancellationToken cancellationToken)
    {
        var replacementId = fields?.ReplacementReturnId ?? request.ReplacementReturnId;
        if (replacementId is { } returnId)
        {
            if (request.ReplacementReturnId is { } selectedReturn && selectedReturn != returnId)
                throw FileError("Yêu cầu giao bù đã chọn không khớp với file Excel.");
            var replacement = await ReplacementAsync(returnId, storeId, cancellationToken);
            if (replacement.Resolution != "REPLACEMENT" || (request.SupplierId != Guid.Empty && request.SupplierId != replacement.SupplierId) ||
                (fields?.ReplacementReturnNumber is { } returnNumber && returnNumber != replacement.ReturnNumber) ||
                (fields?.OriginalReceiptNumber is { } originalNumber && originalNumber != replacement.ReceiptNumber))
                throw FileError("Thông tin giao bù hoặc phiếu nhập gốc không khớp với yêu cầu tại cửa hàng.");
            var originalPlan = await context.GoodsReceipts.AsNoTracking().Where(receipt => receipt.Id == replacement.ReceiptId && receipt.StoreId == storeId)
                .Select(receipt => receipt.PurchasePlanId).SingleAsync(cancellationToken);
            var receivingPlan = originalPlan is { } planId && await context.PurchasePlans.AsNoTracking().AnyAsync(plan => plan.Id == planId && plan.StoreId == storeId &&
                (plan.Status == "ORDERED" || plan.Status == "PARTIALLY_RECEIVED"), cancellationToken) ? originalPlan : null;
            if (request.PurchasePlanId is { } pinnedPlan && pinnedPlan != receivingPlan)
                throw FileError("Kế hoạch đã chọn không khớp với yêu cầu giao bù.");
            request = request with {ReplacementReturnId = returnId, SupplierId = replacement.SupplierId, PurchasePlanId = receivingPlan};
        }
        if (fields?.PlanNumber is { } number)
        {
            if (permissions is not null && !await permissions.HasAsync("REPLENISHMENT.READ", cancellationToken))
                throw new ForbiddenException("You do not have permission to read purchase plans.");
            var plan = await context.PurchasePlans.AsNoTracking()
                .Where(p => p.StoreId == storeId && p.PlanNumber == number)
                .Select(p => new { p.Id, p.SupplierId }).SingleOrDefaultAsync(cancellationToken)
                ?? throw FileError("Mã kế hoạch trong file không tồn tại tại cửa hàng.");
            if (request.PurchasePlanId is { } selected && selected != plan.Id)
                throw FileError("Kế hoạch đã chọn không khớp với file Excel.");
            if (request.ReplacementReturnId is not null && request.PurchasePlanId != plan.Id)
                throw FileError("Kế hoạch trong file không thuộc yêu cầu giao bù gốc.");
            if (request.SupplierId != Guid.Empty && request.SupplierId != plan.SupplierId)
                throw FileError("Nhà cung cấp đã chọn không khớp với kế hoạch trong file.");
            request = request with { PurchasePlanId = plan.Id, SupplierId = plan.SupplierId };
        }
        if (fields?.SupplierName is { } name)
        {
            var suppliers = await context.Suppliers.AsNoTracking()
                .Where(s => s.StoreId == storeId && s.Name == name)
                .Select(s => s.Id).ToListAsync(cancellationToken);
            if (request.SupplierId != Guid.Empty)
            {
                if (!suppliers.Contains(request.SupplierId)) throw FileError("Nhà cung cấp trong file không khớp với phiếu nhập.");
            }
            else if (suppliers.Count == 1) request = request with { SupplierId = suppliers[0] };
            else throw FileError("Không xác định được nhà cung cấp trong file. Chọn nhà cung cấp hoặc sửa tên trong Excel.");
        }
        return request;
    }

    private async Task<ReceiptReturnView> ReplacementAsync(Guid id, Guid store, CancellationToken token) =>
        (await GoodsReceiptReturns.ReadAsync(context, store, token)).SingleOrDefault(row => row.Id == id)
        ?? throw FileError("Yêu cầu giao bù trong file không tồn tại tại cửa hàng.");

    private static ReceiptImportRequest ApplyFields(ReceiptImportRequest request, ReceiptTemplateFields? fields) => fields is null ? request with { ReceivedAt = null } : request with
    {
        ReceivedAt = null,
        SupplierInvoiceNumber = fields.SupplierInvoiceNumber ?? request.SupplierInvoiceNumber,
        SupplierInvoiceDate = fields.SupplierInvoiceDate ?? request.SupplierInvoiceDate,
        SupplierDeliveryReference = request.OverrideDeliveryReference ? Texts.Clean(request.SupplierDeliveryReference) : fields.SupplierDeliveryReference ?? request.SupplierDeliveryReference,
        Note = fields.Note ?? request.Note
    };

    private sealed record AnalysedRow(ReceiptImportRow Row, GoodsReceiptItemRequest? Item, long Conversion = 0);

    private async Task<List<AnalysedRow>> AnalyseAsync(
        ReceiptImportRequest request, IReadOnlyList<ReceiptSheetRow> sheetRows, Guid storeId,
        CancellationToken cancellationToken)
    {
        await receipts.EnsureSupplierUsableAsync(storeId, request.SupplierId, cancellationToken);
        var now = clock.UtcNow;
        var receivedAt = request.ReceivedAt ?? now;
        GoodsReceiptService.EnsureNotFuture(receivedAt, now);
        var today = BusinessCalendar.Today(now);
        var receivedOn = BusinessCalendar.Today(receivedAt);

        var catalog = await LoadCatalogAsync(storeId, sheetRows, cancellationToken);
        var rows = sheetRows.Select(row => Analyse(row, catalog, today, receivedOn)).ToList();
        var matchingRows = rows.Where(r => r.Item is not null)
            .ToLookup(r => ReceiptImportChecks.DuplicateKey(r.Item!), r => r.Row.RowNumber);

        var subtotal = 0m;
        var quantities = new Dictionary<Guid, decimal>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.Item is null)
            {
                continue;
            }

            ReceiptImportError? error = null;
            var receivedBase = quantities.GetValueOrDefault(row.Item.StoreProductId) + (decimal)row.Item.ReceivedQuantity * row.Conversion;
            var otherRow = matchingRows[ReceiptImportChecks.DuplicateKey(row.Item)]
                .FirstOrDefault(number => number != row.Row.RowNumber);
            if (otherRow != 0)
            {
                error = new(ReceiptSheetColumns.Row, $"Duplicate of Excel row {otherRow}.");
            }
            else if (receivedBase > long.MaxValue)
            {
                error = new(ReceiptSheetColumns.Quantity, "The combined receipt quantity exceeds the supported limit.");
            }
            else if (subtotal + row.Row.LineTotalAmount!.Value > ReceiptImportChecks.MaxAmount)
            {
                error = new(ReceiptSheetColumns.Row, "The receipt total exceeds the allowed limit.");
            }
            else
            {
                subtotal += row.Row.LineTotalAmount.Value;
                quantities[row.Item.StoreProductId] = receivedBase;
            }

            if (error is not null)
            {
                rows[index] = new(row.Row with { Errors = [error] }, null);
            }
        }

        if (request.ReplacementReturnId is { } returnId)
        {
            var replacement = await ReplacementAsync(returnId, storeId, cancellationToken);
            var limits = replacement.Lines.GroupBy(line => line.StoreProductId).ToDictionary(group => group.Key, group => group.Sum(line => (decimal)line.RemainingBaseQuantity));
            var accepted = rows.Where(row => row.Item is not null).GroupBy(row => row.Item!.StoreProductId)
                .ToDictionary(group => group.Key, group => group.Sum(row => (decimal)(row.Item!.ReceivedQuantity - row.Item.RejectedQuantity) * row.Conversion));
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                if (row.Item is not null && (!limits.ContainsKey(row.Item.StoreProductId) || accepted[row.Item.StoreProductId] > limits[row.Item.StoreProductId]))
                    rows[index] = new(row.Row with {Errors = [new(ReceiptSheetColumns.Quantity, "Số lượng hàng đạt vượt số còn cần giao bù hoặc sản phẩm không thuộc yêu cầu gốc.")]}, null);
            }
        }
        return rows;
    }

    private async Task<(IReadOnlyList<ReceiptSheetRow> Rows, ReceiptTemplateFields? Fields)> ReadAsync(ReceiptImportFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            throw FileError("Upload the filled template as an .xlsx file in the field \"file\".");
        }

        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            throw FileError("Only .xlsx files (the AgriSage template) are accepted.");
        }

        if (file.Length > ReceiptImportRules.MaxFileBytes)
        {
            throw FileError("The file is larger than 2 MB.");
        }

        // Copied with a hard limit: the declared length is not trusted.
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await file.Content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > ReceiptImportRules.MaxFileBytes)
            {
                throw FileError("The file is larger than 2 MB.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        var rows = spreadsheet.Read(buffer, ReceiptImportRules.MaxRows);

        if (rows.Count == 0) throw FileError("The receipt sheet has no data rows.");
        buffer.Position = 0;
        return (rows, spreadsheet.ReadHeader(buffer));
    }

    // Store products whose store SKU or product SKU appears in the file, with their packagings, in one query.
    private async Task<List<StoreProduct>> LoadCatalogAsync(
        Guid storeId, IReadOnlyList<ReceiptSheetRow> rows, CancellationToken cancellationToken)
    {
        var keys = rows.Select(r => Key(r.Sku)).OfType<string>().Distinct().ToList();

        return await context.StoreProducts.AsNoTracking()
            .Include(sp => sp.Product).ThenInclude(p => p.Packagings).ThenInclude(p => p.Unit)
            .Where(sp => sp.StoreId == storeId
                && ((sp.StoreSku != null && keys.Contains(sp.StoreSku.Trim().ToLower())) || keys.Contains(sp.Product.Sku.ToLower())))
            .ToListAsync(cancellationToken);
    }

    private static AnalysedRow Analyse(ReceiptSheetRow row, List<StoreProduct> catalog, DateOnly today, DateOnly receivedOn)
    {
        var errors = new List<ReceiptImportError>();
        void Error(string column, string message) => errors.Add(new ReceiptImportError(column, message));

        long? quantity = null;
        if (string.IsNullOrWhiteSpace(row.Quantity))
        {
            Error(ReceiptSheetColumns.Quantity, "Required.");
        }
        else if (ReceiptImportValues.TryParseQuantity(row.Quantity, out var parsedQuantity))
        {
            quantity = parsedQuantity;
        }
        else
        {
            Error(ReceiptSheetColumns.Quantity, "Must be a whole number of packages, at least 1.");
        }

        long? rejectedQuantity = 0;
        if (!string.IsNullOrWhiteSpace(row.RejectedQuantity))
        {
            if (row.RejectedQuantity.Trim() == "0") rejectedQuantity = 0;
            else if (ReceiptImportValues.TryParseQuantity(row.RejectedQuantity, out var rejected)) rejectedQuantity = rejected;
            else { rejectedQuantity = null; Error(ReceiptSheetColumns.RejectedQuantity, "Số lượng lỗi phải là số nguyên không âm."); }
        }
        if (quantity.HasValue && rejectedQuantity > quantity)
        {
            Error(ReceiptSheetColumns.RejectedQuantity, "Số lượng lỗi không được vượt số lượng thực nhận.");
            rejectedQuantity = null;
        }
        var qualityNote = Texts.Clean(row.QualityNote);
        if (qualityNote?.Length > 500) Error(ReceiptSheetColumns.QualityNote, "Ghi chú chất lượng tối đa 500 ký tự.");

        decimal? unitCost = null;
        if (string.IsNullOrWhiteSpace(row.UnitCost))
        {
            Error(ReceiptSheetColumns.UnitCost, "Required.");
        }
        else if (ReceiptImportValues.TryParseMoney(row.UnitCost, out var parsedCost) && parsedCost <= ReceiptImportChecks.MaxAmount)
        {
            unitCost = parsedCost;
        }
        else
        {
            Error(ReceiptSheetColumns.UnitCost, "Must be a number ≥ 0 with at most 2 decimals (dot as decimal separator).");
        }

        var lotNumber = Texts.Clean(row.LotNumber);
        if (lotNumber?.Length > ReceiptImportRules.MaxLotNumberLength)
        {
            Error(ReceiptSheetColumns.LotNumber, $"At most {ReceiptImportRules.MaxLotNumberLength} characters.");
        }

        var expiryDate = Date(row.ExpiryDate, ReceiptSheetColumns.ExpiryDate, Error, out var expiryValid);
        var manufactureDate = Date(row.ManufactureDate, ReceiptSheetColumns.ManufactureDate, Error, out var manufactureValid);

        var storeProduct = FindStoreProduct(row.Sku, catalog, Error);
        var packaging = storeProduct is null ? null : FindPackaging(row.Packaging, storeProduct.Product, Error);
        if (storeProduct is { IsActive: false })
        {
            Error(ReceiptSheetColumns.Sku, "The store product is inactive.");
        }

        if (packaging is not null && quantity > long.MaxValue / packaging.ConversionToBase)
        {
            Error(ReceiptSheetColumns.Quantity, "The quantity exceeds the allowed limit for this packaging.");
        }

        decimal? lineTotal = null;
        if (quantity is long count && unitCost is decimal cost)
        {
            if (cost > ReceiptImportChecks.MaxAmount / count)
            {
                Error(ReceiptSheetColumns.UnitCost, "The line total exceeds the allowed limit.");
            }
            else
            {
                lineTotal = rejectedQuantity.HasValue ? (count - rejectedQuantity.Value) * cost : null;
            }
        }

        if (storeProduct is not null && packaging is not null && expiryValid && manufactureValid)
        {
            var violation = ReceiptItemRules.Check(
                storeProduct.Product, packaging, lotNumber, manufactureDate, expiryDate, today, receivedOn);
            if (violation is not null)
            {
                Error(ColumnOf(violation.Field), violation.Message);
            }
        }

        var result = new ReceiptImportRow(
            row.RowNumber, Texts.Clean(row.Sku), Texts.Clean(row.Packaging), storeProduct?.Id, packaging?.Id,
            storeProduct?.Product.Name, quantity, unitCost, lotNumber, expiryDate, manufactureDate,
            lineTotal, errors, RejectedQuantity: rejectedQuantity,
            AcceptedQuantity: quantity.HasValue && rejectedQuantity.HasValue ? quantity - rejectedQuantity : null, QualityNote: qualityNote);

        var item = errors.Count == 0
            ? new GoodsReceiptItemRequest(
                storeProduct!.Id, packaging!.Id, quantity!.Value, unitCost!.Value, lotNumber, manufactureDate, expiryDate,
                RejectedQuantity: rejectedQuantity!.Value, QualityNote: qualityNote)
            : null;

        return new AnalysedRow(result, item, packaging?.ConversionToBase ?? 0);
    }

    private static DateOnly? Date(string? text, string column, Action<string, string> error, out bool valid)
    {
        valid = true;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (ReceiptImportValues.TryParseDate(text, out var date))
        {
            return date;
        }

        valid = false;
        error(column, "Use a date cell or the text yyyy-MM-dd / dd/MM/yyyy.");
        return null;
    }

    // Store SKU first (what the template lists when the store set one), then the product SKU.
    private static StoreProduct? FindStoreProduct(string? sku, List<StoreProduct> catalog, Action<string, string> error)
    {
        var key = Key(sku);
        if (key is null)
        {
            error(ReceiptSheetColumns.Sku, "Required.");
            return null;
        }

        var byStoreSku = catalog.Where(sp => Key(sp.StoreSku) == key).ToList();
        if (byStoreSku.Count > 1)
        {
            error(ReceiptSheetColumns.Sku, "Several store products use this store SKU; fix the store SKUs first.");
            return null;
        }

        var match = byStoreSku.SingleOrDefault() ?? catalog.SingleOrDefault(sp => Key(sp.Product.Sku) == key);
        if (match is null)
        {
            error(ReceiptSheetColumns.Sku, "No product of this store has this SKU (see the Products sheet of the template).");
        }

        return match;
    }

    // Barcode, packaging name or unit name/code; when several match, the only ACTIVE purchase packaging among them wins.
    private static ProductPackaging? FindPackaging(string? text, Product product, Action<string, string> error)
    {
        var key = Key(text);
        if (key is null)
        {
            error(ReceiptSheetColumns.Packaging, "Required.");
            return null;
        }

        var matches = product.Packagings
            .Where(p => !p.IsDeleted
                && (Key(p.Barcode) == key || Key(p.PackagingName) == key || Key(p.Unit.Name) == key || Key(p.Unit.Code) == key))
            .ToList();
        if (matches.Count > 1)
        {
            var purchasable = matches.Where(p => p.IsPurchaseUnit && p.Status == PackagingStatus.Active).ToList();
            if (purchasable.Count == 1)
            {
                return purchasable[0];
            }
        }

        switch (matches.Count)
        {
            case 1:
                return matches[0];
            case 0:
                error(ReceiptSheetColumns.Packaging, "No packaging of this product matches (use Packaging or Barcode from the Products sheet).");
                return null;
            default:
                error(ReceiptSheetColumns.Packaging, "Several packagings of this product match; use the barcode.");
                return null;
        }
    }

    private static string ColumnOf(ReceiptItemField field) => field switch
    {
        ReceiptItemField.Product => ReceiptSheetColumns.Sku,
        ReceiptItemField.Packaging => ReceiptSheetColumns.Packaging,
        ReceiptItemField.LotNumber => ReceiptSheetColumns.LotNumber,
        ReceiptItemField.ExpiryDate => ReceiptSheetColumns.ExpiryDate,
        ReceiptItemField.ManufacturingDate => ReceiptSheetColumns.ManufactureDate,
        _ => ReceiptSheetColumns.Row
    };

    private static string? Key(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static ValidationException ImportFieldError(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });

    private static ValidationException FileError(string message) =>
        new(new Dictionary<string, string[]> { ["file"] = [message] });
}
