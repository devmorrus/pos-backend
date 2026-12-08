using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MorrusPOS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBusinessIdToRefreshTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Some installations already have this column from a newer tenant-isolation schema.
            migrationBuilder.Sql("""
                ALTER TABLE refresh_tokens ADD COLUMN IF NOT EXISTS "BusinessId" uuid;

                UPDATE refresh_tokens rt
                SET "BusinessId" = u."BusinessId"
                FROM users u
                WHERE rt."UserId" = u."Id" AND rt."BusinessId" IS NULL;

                ALTER TABLE refresh_tokens ALTER COLUMN "BusinessId" SET NOT NULL;

                CREATE INDEX IF NOT EXISTS "IX_refresh_tokens_BusinessId"
                    ON refresh_tokens ("BusinessId");

                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_constraint
                        WHERE conrelid = 'refresh_tokens'::regclass
                          AND conname = 'FK_refresh_tokens_businesses_BusinessId'
                    ) THEN
                        ALTER TABLE refresh_tokens
                            ADD CONSTRAINT "FK_refresh_tokens_businesses_BusinessId"
                            FOREIGN KEY ("BusinessId") REFERENCES businesses ("Id") ON DELETE RESTRICT;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_refresh_tokens_businesses_BusinessId",
                table: "refresh_tokens");

            migrationBuilder.DropIndex(
                name: "IX_refresh_tokens_BusinessId",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "BusinessId",
                table: "refresh_tokens");
        }
    }
}
