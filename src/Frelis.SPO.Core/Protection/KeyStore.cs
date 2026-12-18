using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Protection;

/// <summary>The keys of one tenant in the key table (D-93, card P1.F16.3a): reading, making and destroying wrapped keys.</summary>
/// <remarks>
/// <para>A key is 32 random bytes, stored wrapped under its parent (<see cref="KeyWrap"/>). The company key of a company hangs
/// under the tenant root; a purpose key and the key of a data subject hang under the company key when they belong to a company, else
/// under the root. The root is not in the table; the caller passes it.</para>
/// <para>A key is made on first need, inside the caller's transaction. Two first uses at once meet at the unique index of the active
/// keys: the one that loses rolls its insert back to a savepoint and reads the winner's key, and its transaction goes on. Under
/// an isolation level that hides the winner's row, the violation reaches the caller and the work is to be run again.</para>
/// <para>Every statement names the tenant, and every value is a parameter. Nothing here caches, and nothing calls it yet: providers
/// of the root key, the cache and the typed errors come with card P1.F16.3c.</para>
/// </remarks>
internal sealed class KeyStore
{
    private const int NewState = (int)KeyState.Active;

    private readonly SchemaTable table;
    private readonly Guid tenant;
    private readonly TimeProvider clock;
    private readonly ValueCodec.RandomFill random;

    /// <summary>The keys of one tenant.</summary>
    /// <param name="table">The key table of the model.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="clock">The clock of key ids and times.</param>
    /// <param name="random">The source of keys and nonces, for test vectors; null for the system's.</param>
    public KeyStore(SchemaTable table, Guid tenantId, TimeProvider clock, ValueCodec.RandomFill? random = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(clock);
        this.table = table;
        tenant = tenantId;
        this.clock = clock;
        this.random = random ?? RandomNumberGenerator.Fill;
    }

    /// <summary>Which key is meant: its kind, its owner and the company above it.</summary>
    internal readonly struct Slot
    {
        private Slot(KeyKind kind, string owner, Guid companyId)
        {
            Kind = kind;
            Owner = owner;
            CompanyId = companyId;
        }

        public KeyKind Kind { get; }

        /// <summary>The owner as the table holds it: empty for the tenant, a company id, or a data subject's class and key.</summary>
        public string Owner { get; }

        /// <summary>The company the key belongs to, or <see cref="Guid.Empty"/> for a key of the tenant.</summary>
        public Guid CompanyId { get; }

        /// <summary>The company whose key is the parent; null when the key hangs under the tenant root.</summary>
        public Guid? ParentCompany => Kind == KeyKind.Company || CompanyId == Guid.Empty ? null : CompanyId;

        /// <summary>The key of one company.</summary>
        public static Slot Company(Guid companyId) => companyId == Guid.Empty
            ? throw new ArgumentException("A company key belongs to a company.", nameof(companyId))
            : new(KeyKind.Company, companyId.ToString("D"), companyId);

        /// <summary>A purpose key of a company, or of the tenant when <paramref name="companyId"/> is empty (company mode off, or a row of no company).</summary>
        public static Slot Purpose(KeyKind kind, Guid companyId) =>
            (kind is KeyKind.Privacy or KeyKind.Retention or KeyKind.Unattributed or KeyKind.Search
                || (kind == KeyKind.Security && companyId == Guid.Empty))
                ? new(kind, companyId == Guid.Empty ? string.Empty : companyId.ToString("D"), companyId)
                : throw new ArgumentException("Not a purpose key.", nameof(kind));

        /// <summary>The slot of a key row that exists, found by its kind and owner as the table holds them (rotation, card P1.F16.3b).</summary>
        public static Slot Existing(KeyKind kind, string owner, Guid companyId) => new(kind, owner, companyId);

        /// <summary>The key of one data subject.</summary>
        /// <param name="subject">The entity id of the subject's class; for a class of a hierarchy its root's, so the person has one key.</param>
        /// <param name="rowKey">The key of the subject's row.</param>
        /// <param name="companyId">The subject's company when its class is company-owned, else <see cref="Guid.Empty"/>: such a person may be referred to from any company.</param>
        public static Slot Person(EntityId subject, object rowKey, Guid companyId) =>
            new(KeyKind.Person, subject.Value.ToString("D") + ":" + BoundData.RowKeyText(rowKey), companyId);
    }

    /// <summary>The key with an id, whatever its state; null when the tenant has none.</summary>
    public async ValueTask<KeyRecord?> FindAsync(bool async, ISpoConnection connection, Guid keyId, CancellationToken cancellationToken)
    {
        var key = new SpoKeyValue(tenant, keyId);
        var row = async ? await connection.ReadRowAsync(table, key, cancellationToken) : connection.ReadRow(table, key);
        return row is null ? null : Read(row);
    }

    /// <summary>The active key of a slot; null when it has none.</summary>
    public async ValueTask<KeyRecord?> FindActiveAsync(bool async, ISpoConnection connection, Slot slot, CancellationToken cancellationToken)
    {
        var query = new SpoQuery(table,
            new SpoAndPredicate(
                new SpoAndPredicate(Equal(KeyTable.TenantId, tenant), Equal(KeyTable.Owner, slot.Owner)),
                new SpoAndPredicate(Equal(KeyTable.Kind, (int)slot.Kind), Equal(KeyTable.State, NewState))),
            [], null, null);
        var rows = async ? await connection.QueryAsync(query, cancellationToken) : connection.Query(query);
        // The owner is compared again as ordinal text, so a database that compares more loosely never hands out another owner's key.
        foreach (var row in rows)
            if (Read(row) is var record && string.Equals(record.Owner, slot.Owner, StringComparison.Ordinal))
                return record;
        return null;
    }

    /// <summary>
    /// A key of the tenant that hangs under the root and is not destroyed, the first by id; null when the tenant has none. Its wrap is the
    /// check value of the root key (card P1.F16.3c): only the right root unwraps it.
    /// </summary>
    public async ValueTask<KeyRecord?> FindUnderRootAsync(bool async, ISpoConnection connection, CancellationToken cancellationToken)
    {
        var query = new SpoQuery(table,
            new SpoAndPredicate(
                new SpoAndPredicate(Equal(KeyTable.TenantId, tenant), Equal(KeyTable.ParentId, Guid.Empty)),
                new SpoComparisonPredicate(KeyTable.State, SpoComparisonOperator.NotEqual, (int)KeyState.Destroyed)),
            [new SpoOrdering(KeyTable.KeyId, false)], null, 1);
        var rows = async ? await connection.QueryAsync(query, cancellationToken) : connection.Query(query);
        return rows.Count == 0 ? null : Read(rows[0]);
    }

    /// <summary>Whether the tenant has any key row, a tombstone included.</summary>
    public async ValueTask<bool> AnyAsync(bool async, ISpoConnection connection, CancellationToken cancellationToken)
    {
        var query = new SpoQuery(table, Equal(KeyTable.TenantId, tenant), [], null, 1);
        var rows = async ? await connection.QueryAsync(query, cancellationToken) : connection.Query(query);
        return rows.Count > 0;
    }

    /// <summary>
    /// The active key of a slot, made under its place in the hierarchy when it has none, the company key above it first. Null when that
    /// company key exists and does not unwrap under <paramref name="rootKey"/>.
    /// </summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="connection">The connection of the transaction.</param>
    /// <param name="transaction">The transaction the key is made in.</param>
    /// <param name="savepoint">A savepoint of the transaction not used before, on each call.</param>
    /// <param name="slot">The key wanted.</param>
    /// <param name="rootKey">The tenant's root key, 32 bytes.</param>
    /// <param name="cancellationToken">Cancels the statements.</param>
    public async ValueTask<KeyRecord?> GetOrCreateAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint,
        Slot slot, ReadOnlyMemory<byte> rootKey, CancellationToken cancellationToken)
    {
        if (await FindActiveAsync(async, connection, slot, cancellationToken) is { } found)
            return found;
        if (slot.ParentCompany is not { } company)
            return await CreateAsync(async, connection, transaction, savepoint(), slot, Guid.Empty, rootKey, cancellationToken);

        // A company key hangs under the root, so this goes one level deep.
        if (await GetOrCreateAsync(async, connection, transaction, savepoint, Slot.Company(company), rootKey, cancellationToken) is not { } parent)
            return null;
        var parentKey = new byte[ValueCodec.KeyLength];
        try
        {
            return TryUnwrap(parent, rootKey.Span, parentKey)
                ? await CreateAsync(async, connection, transaction, savepoint(), slot, parent.Id, parentKey, cancellationToken)
                : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parentKey);
        }
    }

    /// <summary>
    /// Makes a new active key for a slot under a parent. When the slot got an active key meanwhile, the insert is rolled back to the
    /// savepoint and that key is returned instead, wrapped under whatever parent its maker gave it.
    /// </summary>
    /// <exception cref="SpoValueException">The owner is longer than the table takes (SPO1084).</exception>
    public async ValueTask<KeyRecord> CreateAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, SpoSavepoint savepoint,
        Slot slot, Guid parentId, ReadOnlyMemory<byte> parentKey, CancellationToken cancellationToken)
    {
        // SQLite would store a longer text, and another provider would refuse it: the same answer everywhere.
        if (slot.Owner.Length > KeyTable.OwnerLength)
            throw SpoValueException.KeyTooLong(table.Name, KeyTable.Owner);
        var now = clock.GetUtcNow();
        var id = SpoGuid.NewVersion7(clock, now);
        var record = new KeyRecord
        {
            Id = id,
            Kind = slot.Kind,
            Owner = slot.Owner,
            ParentId = parentId,
            Wrapped = NewWrappedKey(parentKey.Span, KeyWrap.BoundData(tenant, id, parentId, slot.Kind, slot.Owner)),
            State = KeyState.Active,
            Created = WholeMicroseconds(now),
        };
        object?[] values = [tenant, record.Id, (int)record.Kind, record.Owner, record.ParentId, record.Wrapped, (int)record.State, record.Created, null, null];

        if (async)
            await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        else
            transaction.CreateSavepoint(savepoint);
        try
        {
            if (async)
                await connection.InsertAsync(transaction, table, values, cancellationToken);
            else
                connection.Insert(transaction, table, values);
        }
        catch (Exception failure) when (IsTaken(connection, failure))
        {
            // Ends the savepoint too. Not cancelled: the transaction must not be left inside it.
            if (async)
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            else
                transaction.RollbackToSavepoint(savepoint);
            if (await FindActiveAsync(async, connection, slot, cancellationToken) is { } winner)
                return winner;
            throw;
        }
        if (async)
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        else
            transaction.ReleaseSavepoint(savepoint);
        return record;
    }

    /// <summary>
    /// Destroys a key: its wrapped bytes are removed and the row stays as a tombstone with the time and the reason. False when the
    /// tenant has no such key or it is destroyed already, whose time and reason stay.
    /// </summary>
    /// <remarks>The storage step only; what destroying a subject's key also clears comes with card P1.F16.6.</remarks>
    /// <exception cref="ArgumentException">The reason is blank or longer than the table takes.</exception>
    public async ValueTask<bool> DestroyAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Guid keyId, string reason,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > KeyTable.ReasonLength)
            throw new ArgumentException("The reason is too long.", nameof(reason));
        if (await FindAsync(async, connection, keyId, cancellationToken) is not { State: not KeyState.Destroyed } existing)
            return false;
        SpoColumnValue[] changes =
        [
            new(KeyTable.Wrapped, null),
            new(KeyTable.State, (int)KeyState.Destroyed),
            new(KeyTable.DestroyedAt, WholeMicroseconds(clock.GetUtcNow())),
            new(KeyTable.Reason, reason),
        ];
        // The owner of a person's key names the person's row key, which can itself be personal data (a natural key): the tombstone keeps the key id instead.
        if (existing.Kind == KeyKind.Person)
            changes = [.. changes, new SpoColumnValue(KeyTable.Owner, keyId.ToString("D"))];
        var key = new SpoKeyValue(tenant, keyId);
        var changed = async
            ? await connection.UpdateAsync(transaction, table, key, changes, null, null, cancellationToken)
            : connection.Update(transaction, table, key, changes, null, null);
        return changed == 1;
    }

    /// <summary>Every key row of the tenant, a tombstone included, or those of one kind; in key id order.</summary>
    public async ValueTask<List<KeyRecord>> ListAsync(bool async, ISpoConnection connection, KeyKind? kind, CancellationToken cancellationToken)
    {
        SpoPredicate where = kind is { } only ? new SpoAndPredicate(Equal(KeyTable.TenantId, tenant), Equal(KeyTable.Kind, (int)only)) : Equal(KeyTable.TenantId, tenant);
        var query = new SpoQuery(table, where, [new SpoOrdering(KeyTable.KeyId, false)], null, null);
        var rows = async ? await connection.QueryAsync(query, cancellationToken) : connection.Query(query);
        var list = new List<KeyRecord>(rows.Count);
        foreach (var row in rows)
            list.Add(Read(row));
        return list;
    }

    /// <summary>Every key row of one owner and kind in this tenant, active and retired alike, in key id order (card P1.F17.3a).</summary>
    public async ValueTask<List<KeyRecord>> ListOwnerAsync(bool async, ISpoConnection connection, KeyKind kind, string owner, CancellationToken cancellationToken)
    {
        var query = new SpoQuery(table,
            new SpoAndPredicate(
                new SpoAndPredicate(Equal(KeyTable.TenantId, tenant), Equal(KeyTable.Owner, owner)),
                Equal(KeyTable.Kind, (int)kind)),
            [new SpoOrdering(KeyTable.KeyId, false)], null, null);
        var rows = async ? await connection.QueryAsync(query, cancellationToken) : connection.Query(query);
        var list = new List<KeyRecord>(rows.Count);
        foreach (var row in rows)
            if (Read(row) is var record && string.Equals(record.Owner, owner, StringComparison.Ordinal))
                list.Add(record);
        return list;
    }

    /// <summary>
    /// Retires an active key and makes a new active key of the same kind and owner under the same parent, in the caller's transaction. The new key's bytes
    /// are wrapped under <paramref name="parentKey"/>, which must be the unwrapped parent of <paramref name="old"/>.
    /// </summary>
    /// <returns>The new key.</returns>
    /// <exception cref="InvalidOperationException">The key is not active any more: another rotation got there first.</exception>
    public async ValueTask<KeyRecord> ReplaceAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, KeyRecord old, ReadOnlyMemory<byte> parentKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(old);
        SpoColumnValue[] retire = [new(KeyTable.State, (int)KeyState.Retired)];
        var key = new SpoKeyValue(tenant, old.Id);
        // The row is matched by its key only; the caller read it as active in this transaction, and the unique index refuses a second active key below.
        var changed = async
            ? await connection.UpdateAsync(transaction, table, key, retire, null, null, cancellationToken)
            : connection.Update(transaction, table, key, retire, null, null);
        if (changed != 1)
            throw new InvalidOperationException("The key to replace is gone.");
        var now = clock.GetUtcNow();
        var id = SpoGuid.NewVersion7(clock, now);
        var record = new KeyRecord
        {
            Id = id,
            Kind = old.Kind,
            Owner = old.Owner,
            ParentId = old.ParentId,
            Wrapped = NewWrappedKey(parentKey.Span, KeyWrap.BoundData(tenant, id, old.ParentId, old.Kind, old.Owner)),
            State = KeyState.Active,
            Created = WholeMicroseconds(now),
        };
        object?[] values = [tenant, record.Id, (int)record.Kind, record.Owner, record.ParentId, record.Wrapped, (int)record.State, record.Created, null, null];
        if (async)
            await connection.InsertAsync(transaction, table, values, cancellationToken);
        else
            connection.Insert(transaction, table, values);
        return record;
    }

    /// <summary>Stores a key's bytes wrapped again, under another parent key; the id, kind, owner and parent id stay, so the bound data is the same.</summary>
    /// <returns>False when the row is not there any more.</returns>
    public async ValueTask<bool> RewrapAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, KeyRecord record, byte[] wrapped,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        SpoColumnValue[] changes = [new(KeyTable.Wrapped, wrapped)];
        var key = new SpoKeyValue(tenant, record.Id);
        var changed = async
            ? await connection.UpdateAsync(transaction, table, key, changes, null, null, cancellationToken)
            : connection.Update(transaction, table, key, changes, null, null);
        return changed == 1;
    }

    /// <summary>The bytes of a key unwrapped under <paramref name="oldParent"/> and wrapped again under <paramref name="newParent"/>; null when it does not unwrap.</summary>
    public byte[]? Rewrap(KeyRecord record, ReadOnlySpan<byte> oldParent, ReadOnlySpan<byte> newParent)
    {
        ArgumentNullException.ThrowIfNull(record);
        Span<byte> key = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            if (!TryUnwrap(record, oldParent, key))
                return null;
            return KeyWrap.Wrap(newParent, key, KeyWrap.BoundData(tenant, record.Id, record.ParentId, record.Kind, record.Owner), random);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Unwraps a key of this tenant into <paramref name="key"/>; false for a destroyed key and for one that does not authenticate under the parent.</summary>
    public bool TryUnwrap(KeyRecord record, ReadOnlySpan<byte> parentKey, Span<byte> key)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Wrapped is { } wrapped)
            return KeyWrap.TryUnwrap(parentKey, wrapped, KeyWrap.BoundData(tenant, record.Id, record.ParentId, record.Kind, record.Owner), key);
        key.Clear();
        return false;
    }

    private byte[] NewWrappedKey(ReadOnlySpan<byte> parentKey, byte[] boundData)
    {
        Span<byte> key = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            random(key);
            return KeyWrap.Wrap(parentKey, key, boundData, random);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private bool IsTaken(ISpoConnection connection, Exception failure) =>
        failure is SpoUniqueViolationException
        || (connection as ISqlDialectProvider)?.Dialect.MapConstraintViolation(failure, table.Name) is SpoUniqueViolationException;

    private static SpoComparisonPredicate Equal(string column, object value) => new(column, SpoComparisonOperator.Equal, value);

    // What every provider stores exactly (SPO1022).
    private static DateTime WholeMicroseconds(DateTimeOffset moment) =>
        new(moment.UtcTicks - moment.UtcTicks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

    // The values arrive in the column order of KeyTable.Table.
    private static KeyRecord Read(IReadOnlyList<object?> row) => new()
    {
        Id = (Guid)row[1]!, // safe: the columns that are not nullable
        Kind = (KeyKind)(int)row[2]!,
        Owner = (string)row[3]!,
        ParentId = (Guid)row[4]!,
        Wrapped = (byte[]?)row[5],
        State = (KeyState)(int)row[6]!,
        Created = (DateTime)row[7]!,
        DestroyedAt = (DateTime?)row[8],
        Reason = (string?)row[9],
    };
}
