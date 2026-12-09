import { canonical, publication } from "../config/publication.mjs";
import { routes } from "../content/routes.mjs";
export function getStaticPaths() {
  return publication.indexable ? [{ params: { metadata: "sitemap.xml" } }] : [];
}
export function GET() {
  const urls = routes
    .map(([path]) => `<url><loc>${canonical(path)}</loc></url>`)
    .join("");
  return new Response(
    `<?xml version="1.0" encoding="UTF-8"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">${urls}</urlset>`,
    {
      headers: { "Content-Type": "application/xml; charset=utf-8" },
    },
  );
}
