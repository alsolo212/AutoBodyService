using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AutoBodyService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditActorRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "ActorRoles",
                table: "AdminAuditEvents",
                type: "text[]",
                nullable: true);

            // Snapshot roles in the same transaction and statement as the event insert.
            // Existing events remain NULL: their historical roles cannot be reconstructed.
            migrationBuilder.Sql("""
                CREATE FUNCTION snapshot_admin_audit_roles() RETURNS trigger AS $$
                BEGIN
                    SELECT COALESCE(array_agg(r."Name" ORDER BY r."Name") FILTER (WHERE r."Name" IS NOT NULL), ARRAY[]::text[])
                    INTO NEW."ActorRoles"
                    FROM "AspNetUserRoles" ur JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
                    WHERE ur."UserId" = NEW."ActorId";
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER admin_audit_snapshot_roles BEFORE INSERT ON "AdminAuditEvents"
                    FOR EACH ROW EXECUTE FUNCTION snapshot_admin_audit_roles();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM "AdminAuditEvents" WHERE "ActorRoles" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot revert: audit role snapshots exist.';
                    END IF;
                END $$;
                DROP TRIGGER admin_audit_snapshot_roles ON "AdminAuditEvents";
                DROP FUNCTION snapshot_admin_audit_roles();
                """);
            migrationBuilder.DropColumn(
                name: "ActorRoles",
                table: "AdminAuditEvents");
        }
    }
}
