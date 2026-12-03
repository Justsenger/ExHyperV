import baseline from '../../data/gpu-pv-compatibility.json';

export function GET() {
  return new Response(
    JSON.stringify({
      schema_version: baseline.schema_version,
      source: 'live-sample',
      updated_at: baseline.updated_at,
      total_reports: baseline.total_reports,
      rows: baseline.rows,
    }),
    {
      headers: {
        'Content-Type': 'application/json; charset=utf-8',
        'Cache-Control': 'public, max-age=300, stale-while-revalidate=3600',
      },
    },
  );
}
