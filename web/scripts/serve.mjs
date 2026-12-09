import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { extname, resolve } from "node:path";
import { publication } from "../src/config/publication.mjs";

const root = resolve(process.env.ORCHESTRIX_SERVE_DIR ?? "dist");
const port = Number(process.env.ORCHESTRIX_PORT ?? 4173);
const headerText = await readFile(
  new URL("../hosting/headers.example", import.meta.url),
  "utf8",
);
const headers = Object.fromEntries(
  headerText
    .trim()
    .split("\n")
    .map((line) => {
      const separator = line.indexOf(":");
      return [line.slice(0, separator), line.slice(separator + 2)];
    }),
);
if (!publication.indexable)
  headers["X-Robots-Tag"] = "noindex, nofollow, nosnippet, noarchive";
const types = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".webp": "image/webp",
  ".jpg": "image/jpeg",
  ".avif": "image/avif",
  ".txt": "text/plain; charset=utf-8",
  ".xml": "application/xml; charset=utf-8",
};
function send(req, res, status, type, body) {
  res.writeHead(status, {
    ...headers,
    "Content-Type": type,
    "Cache-Control": "no-store",
  });
  res.end(req.method === "HEAD" ? undefined : body);
}
const notFound = await readFile(resolve(root, "404.html"));
createServer(async (req, res) => {
  if (req.method !== "GET" && req.method !== "HEAD")
    return send(req, res, 405, types[".txt"], "Method not allowed");
  const { pathname: path, search } = new URL(req.url, "http://127.0.0.1");
  if (
    !path.startsWith(publication.base) ||
    !/^\/[\w./-]*$/.test(path) ||
    path.split("/").some((part) => part.startsWith("."))
  ) {
    return send(req, res, 404, types[".html"], notFound);
  }
  const local = path.slice(publication.base.length);
  const file = resolve(root, path.endsWith("/") ? local + "index.html" : local);
  const type = types[extname(file)];
  if (type) {
    try {
      return send(req, res, 200, type, await readFile(file));
    } catch (error) {
      if (error.code !== "ENOENT" && error.code !== "EISDIR") {
        console.error(error.code);
        return send(req, res, 500, types[".txt"], "Static file unavailable");
      }
    }
  } else if (!path.endsWith("/")) {
    try {
      await readFile(resolve(file, "index.html"));
      res.writeHead(308, { ...headers, Location: path + "/" + search }).end();
      return;
    } catch (error) {
      if (error.code !== "ENOENT" && error.code !== "ENOTDIR") throw error;
    }
  }
  return send(req, res, 404, types[".html"], notFound);
}).listen(port, "127.0.0.1", function () {
  console.log(
    `Static website at http://127.0.0.1:${this.address().port}${publication.base}`,
  );
});
