using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private static readonly ValueCodec FileNameCodec = new();

    private static ValueCodec.Field NameField(EntityInfo info) => new(info.Metadata.ClrName, info.Table.Name,
        info.Table.Columns[info.ProtectedFileNameColumn].Name, info.PropertyAt(info.ProtectedFileNameColumn));

    private byte[] NameBinding(EntityInfo info, Guid company, Guid fileId) =>
        BoundData.Create(KeyTenant, company, RootOf(info.Metadata), FilesModule.FileNameNumber, fileId);

    private void SealFileName(EntityInfo info, SpoFileBase file, Guid company, UnwrappedKey key)
    {
        var field = NameField(info);
        var name = file.FileName ?? throw SpoValueException.RequiredValueNull(field.Table, field.Column, field.Entity, nameof(file.FileName));
        var stored = FileNameCodec.Encrypt(field, name, key.Id, key.Key, NameBinding(info, company, file.Id));
        ((fileWork ??= new()).SealedNames ??= new(ReferenceEqualityComparer.Instance))[file] = stored;
    }

    private async ValueTask SealRenamedFilesAsync(bool async, CancellationToken ct)
    {
        if (!model.HasProtectedContent)
            return;
        var chain = TenantKeyChain ?? throw new InvalidOperationException("Protected file names need a key chain.");
        foreach (var tracked in PendingSnapshot())
        {
            if (tracked.IsNew || tracked.Excluded || tracked.PendingDelete || tracked.Forgotten
                || tracked.Entity is not SpoFileBase file || ProtectedFileOf(file) is null
                || !tracked.Info.IsChanged(file, tracked.Info.ProtectedFileNameColumn))
                continue;
            var info = tracked.Info;
            await LockFileRowAsync(async, info, file.Id, ct);
            var row = await UnfilteredRowsAsync(async, info,
                new SpoComparisonPredicate(info.Table.PrimaryKey[0], SpoComparisonOperator.Equal, file.Id),
                [info.FindColumnByNumber(FilesModule.ProtectedNameNumber)], 1, ct);
            if (row.Count != 1 || row[0][0] is not byte[] stored)
                throw InvalidFileName(info);

            var keyId = ValueCodec.ReadKeyId(NameField(info), stored);
            var record = await chain.FindKeyRecordAsync(async, connection, KeyTenant, keyId, ct);
            if (record is null || record.State == KeyState.Destroyed)
                throw new SpoContentErasedException(file.Id);
            using var key = record.State == KeyState.Retired
                ? await chain.GetReplacementAsync(async, connection, KeyTenant, record, ct)
                : await chain.GetKeyAsync(async, connection, KeyTenant, keyId, ct);
            if (key is null || key.IsDestroyed)
                throw new SpoContentErasedException(file.Id);
            var company = info.Table.CompanyColumn is null ? Guid.Empty
                : await ReadCompanyAsync(async, info, tracked.Key, null, ct) ?? throw InvalidFileName(info);
            SealFileName(info, file, company, key);
        }
    }

    private bool NeedsSealedFileName(SPOLiteObject entity, out byte[]? stored)
    {
        stored = null;
        return entity is SpoFileBase file
            && ((fileWork?.SealedNames?.TryGetValue(file, out stored) == true) || ProtectedFileOf(file) is not null);
    }

    private void ApplySealedFileName(EntityInfo info, SPOLiteObject entity, object?[] values)
    {
        if (!NeedsSealedFileName(entity, out var stored))
            return;
        values[info.ProtectedFileNameColumn] = string.Empty;
        values[info.FindColumnByNumber(FilesModule.ProtectedNameNumber)] = stored ?? throw InvalidFileName(info);
    }

    private void AddSealedFileNameChanges(EntityInfo info, SPOLiteObject entity, List<SpoColumnValue> changes, List<int> columns)
    {
        var at = columns.IndexOf(info.ProtectedFileNameColumn);
        if (at < 0 || !NeedsSealedFileName(entity, out var stored))
            return;
        changes[at] = changes[at] with { Value = string.Empty };
        var sealedColumn = info.FindColumnByNumber(FilesModule.ProtectedNameNumber);
        changes.Insert(columns.Count, new SpoColumnValue(info.Table.Columns[sealedColumn].Name, stored ?? throw InvalidFileName(info)));
        columns.Add(sealedColumn);
    }

    private async ValueTask OpenFileNameAsync(bool async, EntityInfo asked, object?[] row, CancellationToken ct)
    {
        // A file root is a hierarchy even without a subclass. Use the same column map as materialization.
        var (info, actual) = asked.Levels is null ? (asked, row) : model.ConcreteRow(asked, row, rowScope.Grants);
        var name = info.ProtectedFileNameColumn;
        var denied = rowScope.Grants?.Of(info)?.ReadDenied;
        if (denied is not null && denied[name])
            return;
        var cipher = info.FindColumnByNumber(FilesModule.ProtectedNameNumber);
        var output = asked.Levels is { } levels ? Array.IndexOf(levels[0].Columns, asked.ProtectedFileNameColumn) : name;
        if (actual[cipher] is not byte[] stored)
        {
            var owner = info.FindColumnByNumber(FilesModule.OwnerTypeNumber);
            var field = info.FindColumnByNumber(FilesModule.OwnerFieldNumber);
            if (actual[owner] is Guid ownerType && actual[field] is not null
                && ProtectedFileOf(ownerType, Convert.ToInt32(actual[field], System.Globalization.CultureInfo.InvariantCulture)) is not null)
            {
                if (denied is not null && denied[cipher])
                    row[output] = string.Empty;
                else
                    throw InvalidFileName(info);
            }
            return;
        }

        var fileId = (Guid)info.KeyOf(actual).ValueAt(0)!;
        var company = info.Table.CompanyColumn is null ? Guid.Empty
            : await ReadCompanyAsync(async, info, new SpoKeyValue(fileId), null, ct) ?? throw InvalidFileName(info);
        var opened = await OpenFileNameValueAsync(async, info, fileId, company, stored, ct);
        row[output] = new ProtectedValue(opened ?? string.Empty, opened is null);
    }

    private async ValueTask<string?> OpenFileNameValueAsync(bool async, EntityInfo info, Guid fileId, Guid company, byte[] stored,
        CancellationToken ct)
    {
        var field = NameField(info);
        var chain = TenantKeyChain ?? throw new InvalidOperationException("Protected file names need a key chain.");
        using var key = await chain.GetKeyAsync(async, connection, KeyTenant, ValueCodec.ReadKeyId(field, stored), ct);
        return key.IsDestroyed ? null : (string)FileNameCodec.Decrypt(field, stored, key.Id, key.Key, NameBinding(info, company, fileId));
    }

    private static SpoCiphertextInvalidException InvalidFileName(EntityInfo info) => new(info.Metadata.ClrName, nameof(SpoFileBase.FileName));
}
