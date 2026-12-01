using SpecPilot.Web.Services;

namespace SpecPilot.Tests;

/// <summary>F8 / F12 Text-to-SQL 四道安全鎖（Lock 1 白名單與 Lock 3 LIMIT）單元測試。</summary>
public sealed class SqlSafetyGuardTests
{
    [Fact]
    public void ValidSelect_AutoAppendsLimit50()
    {
        var res = SqlSafetyGuard.Validate("SELECT id, title FROM requirements ORDER BY id;");
        Assert.True(res.IsSafe);
        Assert.Equal("SELECT id, title FROM requirements ORDER BY id LIMIT 50", res.NormalizedSql);
    }

    [Fact]
    public void ValidSelectWithExistingLimit_DoesNotDuplicateLimit()
    {
        var res = SqlSafetyGuard.Validate("SELECT * FROM meetings LIMIT 10");
        Assert.True(res.IsSafe);
        Assert.Equal("SELECT * FROM meetings LIMIT 10", res.NormalizedSql);
    }

    [Fact]
    public void ValidWithCte_IsAllowed()
    {
        var res = SqlSafetyGuard.Validate("WITH stats AS (SELECT proposer, COUNT(*) AS c FROM requirements GROUP BY proposer) SELECT * FROM stats");
        Assert.True(res.IsSafe);
        Assert.Contains("LIMIT 50", res.NormalizedSql);
    }

    [Fact]
    public void StringLiteralContainingForbiddenWord_IsNotFalsePositive()
    {
        var res = SqlSafetyGuard.Validate("SELECT * FROM requirements WHERE title LIKE '%delete%' OR title LIKE '%drop%'");
        Assert.True(res.IsSafe);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("DROP TABLE requirements")]
    [InlineData("DELETE FROM requirements WHERE id = 'REQ-001'")]
    [InlineData("UPDATE requirements SET status = 'pending'")]
    [InlineData("INSERT INTO meetings VALUES ('M99','x','2026-01-01','md',NULL,1)")]
    [InlineData("PRAGMA table_info(requirements)")]
    [InlineData("ATTACH DATABASE 'evil.db' AS evil")]
    [InlineData("SELECT * FROM requirements; DROP TABLE requirements")]
    [InlineData("SELECT * FROM requirements -- comment injection")]
    [InlineData("SELECT * FROM /* hidden */ requirements")]
    [InlineData("SELECT name FROM sqlite_master WHERE type='table'")]
    [InlineData("SELECT * FROM sqlite_schema")]
    public void DangerousOrInvalidSql_IsBlocked(string badSql)
    {
        var res = SqlSafetyGuard.Validate(badSql);
        Assert.False(res.IsSafe);
        Assert.False(string.IsNullOrWhiteSpace(res.BlockedLock));
        Assert.False(string.IsNullOrWhiteSpace(res.BlockedReason));
    }
}
