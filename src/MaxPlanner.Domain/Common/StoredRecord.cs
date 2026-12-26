namespace MaxPlanner.Domain.Common;

/// <summary>The audit rules every stored record shares: the checks of the <c>Rehydrate</c> factories and the time of a change.</summary>
internal static class StoredRecord
{
    /// <summary>
    /// The update time of a change made at <paramref name="nowUtc"/>. It never goes back: after the PC clock was moved
    /// back, the record keeps its previous time, so it still passes <see cref="CheckAudit"/> when it is loaded again.
    /// </summary>
    public static DateTimeOffset NextUpdate(DateTimeOffset previousUpdateUtc, DateTimeOffset nowUtc) =>
        nowUtc > previousUpdateUtc ? nowUtc : previousUpdateUtc;

    /// <summary>Revisions start at 1 (T-05) and a record cannot be updated before it was created.</summary>
    public static DomainError? CheckAudit(DateTimeOffset createdAtUtc, DateTimeOffset updatedAtUtc, long revision)
    {
        if (revision < 1)
        {
            return new DomainError(DomainErrorCodes.InvalidStoredValue, "Revision");
        }

        return updatedAtUtc < createdAtUtc ? new DomainError(DomainErrorCodes.InvalidStoredValue, "UpdatedAtUtc") : null;
    }
}
