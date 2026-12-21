using System.Data.Common;
using TonTuyau.Application.Store;
using TonTuyau.Application.Sync;

namespace TonTuyau.Application.UnitTests.Store;

/// <summary>PostgreSQL's errors, bare or as EF Core wraps them (2.3.1).</summary>
public sealed class DatabaseErrorsTests
{
    [Fact]
    public void A_database_error_is_one_however_deep_it_is_wrapped()
    {
        Refused refused = new("connection refused");
        InvalidOperationException transient = new("likely due to a transient failure", refused);

        Assert.True(DatabaseErrors.IsOne(refused));
        Assert.True(DatabaseErrors.IsOne(transient));
        Assert.True(DatabaseErrors.IsOne(new InvalidOperationException("saving", transient)));
        Assert.Equal("connection refused", RunErrors.ReasonOf(new InvalidOperationException("saving", transient)));
    }

    [Fact]
    public void Another_error_is_not()
    {
        InvalidOperationException other = new("a bug", new IOException("the disk"));

        Assert.False(DatabaseErrors.IsOne(null));
        Assert.False(DatabaseErrors.IsOne(other));
        Assert.Equal("a bug", RunErrors.ReasonOf(other));
    }

    private sealed class Refused(string message) : DbException(message);
}
