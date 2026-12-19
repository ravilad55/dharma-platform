using Microsoft.EntityFrameworkCore.Migrations;

namespace Dharma.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Stops a migration before its first schema change when the database holds data that the migration would lose or contradict.
    /// MySQL commits every schema statement at once, so a migration that fails later cannot be undone.
    /// </summary>
    internal static class MigrationGuard
    {
        /// <summary>
        /// Counts rows into a temporary table whose check constraint accepts only 0. Anything else is MySQL error 3819, which names
        /// <paramref name="refusal"/>. Temporary tables need no stored procedure and commit nothing. A guard left behind by an earlier
        /// refusal on the same connection is removed first. It sees only the moment it runs, so the applications must be stopped.
        /// </summary>
        /// <param name="migrationBuilder">The migration to guard; call this before every other operation.</param>
        /// <param name="table">The name of the temporary table.</param>
        /// <param name="refusal">The name of the check constraint: it is the error message an operator sees.</param>
        /// <param name="rowCount">An SQL expression: the number of rows that stand in the way.</param>
        public static void RefuseIfAny(MigrationBuilder migrationBuilder, string table, string refusal, string rowCount)
        {
            migrationBuilder.Sql($"DROP TEMPORARY TABLE IF EXISTS `{table}`;");
            migrationBuilder.Sql($"CREATE TEMPORARY TABLE `{table}` (`Found` bigint NOT NULL, CONSTRAINT `{refusal}` CHECK (`Found` = 0));");
            migrationBuilder.Sql($"INSERT INTO `{table}` SELECT {rowCount};");
            migrationBuilder.Sql($"DROP TEMPORARY TABLE `{table}`;");
        }
    }
}
