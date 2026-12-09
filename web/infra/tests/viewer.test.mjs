import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";

const source = readFileSync(
  new URL("../modules/site/viewer.js.tftpl", import.meta.url),
  "utf8",
).replace("${jsonencode(domain)}", JSON.stringify("confluxor.io"));
const handler = vm.runInNewContext(source + "\nhandler");
function request(uri, host = "confluxor.io", querystring = {}) {
  return handler({
    request: { uri, querystring, headers: { host: { value: host } } },
  });
}
test("canonical redirection retains path, repeated parameters and encoded delimiters", () => {
  const reply = request("/docs/", "www.confluxor.io", {
    q: { value: "a%26b", multiValue: [{ value: "a%26b" }, { value: "x%2By" }] },
    empty: { value: "" },
  });
  assert.equal(reply.statusCode, 308);
  assert.equal(
    reply.headers.location.value,
    "https://confluxor.io/docs/?q=a%26b&q=x%2By&empty=",
  );
});
test("only canonical hosts can access origin content", () => {
  assert.equal(request("/", "d111.example.net").statusCode, 403);
});
test("directory paths resolve to their own document; missing paths retain their identity", () => {
  for (const [path, expected] of [
    ["/", "/index.html"],
    ["/docs/", "/docs/index.html"],
    ["/missing", "/missing/index.html"],
    ["/images/a.png", "/images/a.png"],
  ]) {
    assert.equal(request(path).uri, expected);
  }
});
