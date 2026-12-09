import { canonical, publication } from "../config/publication.mjs";
export function GET() {
  const body = publication.indexable
    ? `User-agent: *\nAllow: /\nSitemap: ${canonical("sitemap.xml")}\n`
    : "User-agent: *\nDisallow: /\n";
  return new Response(body, {
    headers: { "Content-Type": "text/plain; charset=utf-8" },
  });
}
