import { buildOsNavigationPayload } from '../../../data/os-api.js';

export function GET() {
  return new Response(JSON.stringify(buildOsNavigationPayload()), {
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'public, max-age=300',
    },
  });
}
