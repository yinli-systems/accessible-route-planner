using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AccessCity.API.Data.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20260828120000_AddRouteEdgeOverlays")]
    public partial class AddRouteEdgeOverlays : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE IF NOT EXISTS public.route_edge_overlays
                (
                    "Id" uuid NOT NULL,
                    "RouteEdgeId" bigint NOT NULL,
                    "FromNodeId" bigint NOT NULL,
                    "ToNodeId" bigint NOT NULL,
                    "SubmissionId" uuid NULL,
                    "Latitude" double precision NOT NULL,
                    "Longitude" double precision NOT NULL,
                    "Kind" character varying(50) NOT NULL,
                    "HasBarrier" boolean NULL,
                    "HasStairs" boolean NULL,
                    "HasCurbRamp" boolean NULL,
                    "KerbHeight" double precision NULL,
                    "SurfaceType" character varying(50) NULL,
                    "Smoothness" character varying(50) NULL,
                    "WidthMetres" double precision NULL,
                    "HasTactilePaving" boolean NULL,
                    "Access" character varying(100) NULL,
                    "AppliedAtUtc" timestamp with time zone NOT NULL,
                    "Payload" jsonb NOT NULL DEFAULT '{}'::jsonb,
                    CONSTRAINT "PK_route_edge_overlays" PRIMARY KEY ("Id")
                );
                """);

            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1
                        FROM pg_constraint
                        WHERE conname = 'FK_route_edge_overlays_accessibility_verification_submissions_SubmissionId'
                    ) AND EXISTS (
                        SELECT 1
                        FROM information_schema.tables
                        WHERE table_schema = 'public'
                          AND table_name = 'accessibility_verification_submissions'
                    ) THEN
                        ALTER TABLE public.route_edge_overlays
                            ADD CONSTRAINT "FK_route_edge_overlays_accessibility_verification_submissions_SubmissionId"
                            FOREIGN KEY ("SubmissionId")
                            REFERENCES public.accessibility_verification_submissions ("Id")
                            ON DELETE SET NULL;
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX IF NOT EXISTS "IX_route_edge_overlays_from_to"
                    ON public.route_edge_overlays ("FromNodeId", "ToNodeId");
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX IF NOT EXISTS "IX_route_edge_overlays_applied_at"
                    ON public.route_edge_overlays ("AppliedAtUtc");
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX IF NOT EXISTS "IX_route_edge_overlays_route_edge_id"
                    ON public.route_edge_overlays ("RouteEdgeId");
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX IF EXISTS public."IX_route_edge_overlays_from_to";""");
            migrationBuilder.Sql("""DROP INDEX IF EXISTS public."IX_route_edge_overlays_applied_at";""");
            migrationBuilder.Sql("""DROP INDEX IF EXISTS public."IX_route_edge_overlays_route_edge_id";""");
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS public.route_edge_overlays;
                """);
        }
    }
}
