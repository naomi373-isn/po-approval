using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace PoApproval.Data;

// Keeps an existing database in step with the code, without losing data.
//
// EnsureCreated builds a NEW database with every table and column. It does nothing to a database that already
// exists, so when a version adds a column, older databases are upgraded here: each step checks first and only
// adds what is missing, so running it again is safe. The steps done are written to the SchemaVersion table.
//
// To add a column in a future version: add a step at the end with the next number.
public static class SchemaUpgrader
{
    private static readonly (int Version, string Table, string Column, string Sql)[] Steps =
    {
        (1, "Notifications", "Status",        "ALTER TABLE \"Notifications\" ADD COLUMN \"Status\" INTEGER NOT NULL DEFAULT 0"),
        (2, "Notifications", "Attempts",      "ALTER TABLE \"Notifications\" ADD COLUMN \"Attempts\" INTEGER NOT NULL DEFAULT 0"),
        (3, "Notifications", "NextAttemptAt", "ALTER TABLE \"Notifications\" ADD COLUMN \"NextAttemptAt\" TEXT NULL"),
        (4, "Notifications", "SentAt",        "ALTER TABLE \"Notifications\" ADD COLUMN \"SentAt\" TEXT NULL"),
        (5, "Notifications", "LastError",     "ALTER TABLE \"Notifications\" ADD COLUMN \"LastError\" TEXT NULL"),
        (6, "AspNetUsers",   "DefaultSignature", "ALTER TABLE \"AspNetUsers\" ADD COLUMN \"DefaultSignature\" TEXT NULL"),
        (7, "AspNetUsers",   "AwayUntil",     "ALTER TABLE \"AspNetUsers\" ADD COLUMN \"AwayUntil\" TEXT NULL"),
        (8, "AspNetUsers",   "DelegateId",    "ALTER TABLE \"AspNetUsers\" ADD COLUMN \"DelegateId\" INTEGER NULL"),
        (9, "PurchaseOrders", "AssignedAt",   "ALTER TABLE \"PurchaseOrders\" ADD COLUMN \"AssignedAt\" TEXT NULL"),
        (10, "PurchaseOrders", "RemindedAt",  "ALTER TABLE \"PurchaseOrders\" ADD COLUMN \"RemindedAt\" TEXT NULL"),
    };

    public static int Latest => Steps.Max(s => s.Version);

    public static void Run(AppDbContext db, ILogger log)
    {
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) conn.Open();
        try
        {
            // Better behaviour with several people at once: readers don't block the writer, and a busy database waits 5 s instead of failing.
            Exec(conn, "PRAGMA journal_mode=WAL;");
            Exec(conn, "PRAGMA busy_timeout=5000;");
            Exec(conn, "CREATE TABLE IF NOT EXISTS \"SchemaVersion\" (\"Version\" INTEGER NOT NULL PRIMARY KEY, \"AppliedAt\" TEXT NOT NULL)");

            foreach (var step in Steps)
            {
                if (Scalar(conn, $"SELECT COUNT(*) FROM \"SchemaVersion\" WHERE \"Version\" = {step.Version}") > 0) continue;
                using var tx = conn.BeginTransaction();
                if (!HasColumn(conn, tx, step.Table, step.Column))
                {
                    Exec(conn, step.Sql, tx);
                    log.LogInformation("Database upgraded: step {Version} ({Table}.{Column})", step.Version, step.Table, step.Column);
                }
                Exec(conn, $"INSERT INTO \"SchemaVersion\" (\"Version\", \"AppliedAt\") VALUES ({step.Version}, '{DateTime.UtcNow:O}')", tx);
                tx.Commit();
            }
        }
        finally
        {
            if (opened) conn.Close();
        }
    }

    private static bool HasColumn(DbConnection conn, DbTransaction tx, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static void Exec(DbConnection conn, string sql, DbTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(DbConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
