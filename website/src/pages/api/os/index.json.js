import { buildOsApiIndex } from '../../../data/os-api.js';

export function GET() {
  return new Response(JSON.stringify(buildOsApiIndex()), {
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'public, max-age=300',
    },
  });
}
