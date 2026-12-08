import { buildOsCategoryPayload, listOsCategoryIds } from '../../../data/os-api.js';

export function getStaticPaths() {
  return listOsCategoryIds().map(category => ({
    params: { category },
  }));
}

export function GET({ params }) {
  return new Response(JSON.stringify(buildOsCategoryPayload(params.category)), {
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      'Cache-Control': 'public, max-age=300',
    },
  });
}
