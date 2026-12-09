import assert from "node:assert/strict";
import { test } from "node:test";
import { remaining } from "../../public/countdown.js";
import config from "../../src/config/launch.json" with { type: "json" };

import { describeTarget } from "../../src/components/launch-date.mjs";

test("the configured target round-trips as an absolute UTC second or an unconfirmed date", () => {
  const result = describeTarget(config);
  assert.equal(result?.instant ?? null, config.target);
  assert.equal(config.timeZone, "Europe/London");
});

test("duration carries minutes, hours and days at their absolute boundaries", () => {
  for (const [seconds, expected] of [
    [86401, [1, 0, 0, 1]],
    [86400, [1, 0, 0, 0]],
    [86399, [0, 23, 59, 59]],
    [3600, [0, 1, 0, 0]],
    [3599, [0, 0, 59, 59]],
    [60, [0, 0, 1, 0]],
    [59, [0, 0, 0, 59]],
    [0.001, [0, 0, 0, 1]],
    [0, [0, 0, 0, 0]],
    [-1, [0, 0, 0, 0]],
  ])
    assert.deepEqual(remaining(seconds * 1000), expected);
});

test("offset-equivalent instants and a rescheduled target use elapsed UTC time", () => {
  const target = Date.parse("2030-07-01T12:00:00Z");
  for (const visitor of [
    "2030-07-01T12:59:59+01:00",
    "2030-07-01T03:59:59-08:00",
  ]) {
    assert.deepEqual(remaining(target - Date.parse(visitor)), [0, 0, 0, 1]);
  }
  assert.deepEqual(
    remaining(target + 86400000 - Date.parse("2030-07-01T12:00:00Z")),
    [1, 0, 0, 0],
  );
});

test("launch copy displays the exact confirmed instant in London, including a changed summer date", () => {
  assert.deepEqual(
    describeTarget({ ...config, target: "2026-12-20T23:59:59Z" }),
    {
      instant: "2026-12-20T23:59:59Z",
      date: "Sunday, 20 December 2026",
      time: "23:59:59 GMT",
    },
  );
  assert.equal(
    describeTarget({ ...config, target: "2027-07-01T23:59:59Z" }).time,
    "00:59:59 BST",
  );
  assert.equal(describeTarget({ ...config, target: null }), null);
  for (const invalid of [
    "",
    "2027-02-30T12:00:00Z",
    "2027-03-01",
    "2027-03-01T00:00:00",
  ]) {
    assert.throws(
      () => describeTarget({ ...config, target: invalid }),
      /UTC timestamp/,
    );
  }
});

test("mounted countdown schedules each second, re-reads wall time on resume and stops at expiry", async (t) => {
  const { mount } = await import("../../public/countdown.js");
  const target = Date.parse("2031-02-04T12:01:00Z");
  t.mock.timers.enable({ apis: ["Date", "setTimeout"], now: target - 62000 });
  const fields = Array.from({ length: 4 }, () => ({ textContent: "" }));
  const values = () => fields.map((field) => field.textContent);
  const digits = { hidden: true, querySelectorAll: () => fields };
  const pending = { hidden: true };
  const button = Object.assign(new EventTarget(), { setAttribute() {} });
  const document = Object.assign(new EventTarget(), {
    defaultView: new EventTarget(),
    hidden: false,
  });
  const nodes = { "[data-digits]": digits, "[data-pending]": pending, button };
  mount({
    ownerDocument: document,
    dataset: { target: new Date(target).toISOString() },
    querySelector: (selector) => {
      assert.ok(Object.hasOwn(nodes, selector));
      return nodes[selector];
    },
  });
  assert.deepEqual(values(), ["00", "00", "01", "02"]);
  t.mock.timers.tick(1000);
  assert.deepEqual(values(), ["00", "00", "01", "01"]);
  document.hidden = true;
  document.dispatchEvent(new Event("visibilitychange"));
  t.mock.timers.tick(60000);
  assert.deepEqual(values(), ["00", "00", "01", "01"]);
  document.hidden = false;
  document.defaultView.dispatchEvent(new Event("pageshow"));
  assert.deepEqual(values(), ["00", "00", "00", "01"]);
  button.dispatchEvent(new Event("click"));
  assert.equal(digits.hidden, true);
  t.mock.timers.tick(1000);
  assert.equal(pending.hidden, false);
  button.dispatchEvent(new Event("click"));
  assert.equal(digits.hidden, false);
  assert.deepEqual(values(), ["00", "00", "00", "00"]);
  t.mock.timers.tick(86400000);
  assert.deepEqual(values(), ["00", "00", "00", "00"]);
});
