using System.Data.Common;

namespace TonTuyau.Application.Store;

/// <summary>Which exceptions are the database's, the same answer everywhere one is waited out and tried again.</summary>
public static class DatabaseErrors
{
    /// <summary>
    /// Whether PostgreSQL refused or couldn't be reached. Rarely a bare <see cref="DbException"/>: EF Core wraps a
    /// connection refused or cut in an <see cref="InvalidOperationException"/>, a failed save in a
    /// <c>DbUpdateException</c>, so the causes are looked at too.
    /// </summary>
    public static bool IsOne(Exception? error) => Find(error) is not null;

    /// <returns>The database's own error, itself or among the causes; null when it isn't one of the database.</returns>
    public static DbException? Find(Exception? error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is DbException found)
            {
                return found;
            }
        }

        return null;
    }
}
