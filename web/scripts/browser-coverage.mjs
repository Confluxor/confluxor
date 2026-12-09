const mandatory = { chromium: 71, firefox: 32, webkit: 32 };
export const mandatoryBrowserTests = Object.values(mandatory).reduce(
  (sum, count) => sum + count,
  0,
);

export function browserCoverage(engines) {
  if (
    !Array.isArray(engines) ||
    engines.length !== Object.keys(mandatory).length ||
    new Set(engines.map(({ name }) => name)).size !== engines.length ||
    engines.some(
      ({ name, available }) =>
        !Object.hasOwn(mandatory, name) || typeof available !== "boolean",
    )
  ) {
    throw new Error("Expected one preflight result per mandatory browser.");
  }
  const available = engines.filter((engine) => engine.available);
  const blocked = engines.filter((engine) => !engine.available);
  return {
    status: blocked.length ? "blocked" : "passed",
    available,
    blocked,
    runnableTests: available.reduce(
      (count, engine) => count + mandatory[engine.name],
      0,
    ),
    blockedTests: blocked.reduce(
      (count, engine) => count + mandatory[engine.name],
      0,
    ),
  };
}

export function browserResult(stats, coverage) {
  const values = [
    stats?.expected,
    stats?.unexpected,
    stats?.flaky,
    stats?.skipped,
  ];
  if (values.some((value) => !Number.isSafeInteger(value) || value < 0))
    throw new Error("Playwright did not report valid test counts.");
  const counts = {
    passed: stats.expected,
    failed: stats.unexpected + stats.flaky,
    skipped: stats.skipped,
    blocked: coverage.blockedTests,
  };
  return {
    ...counts,
    passedAllRunnable:
      counts.passed === coverage.runnableTests &&
      counts.failed === 0 &&
      counts.skipped === 0,
  };
}
