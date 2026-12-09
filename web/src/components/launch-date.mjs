export function describeTarget({ target, timeZone }) {
  if (target === null) return null;
  const instant = new Date(target);
  if (
    typeof target !== "string" ||
    !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(target) ||
    !Number.isFinite(instant.getTime()) ||
    instant.toISOString().replace(".000", "") !== target
  ) {
    throw new Error(
      "The launch target must be a valid whole-second UTC timestamp or null.",
    );
  }
  return {
    instant: target,
    date: new Intl.DateTimeFormat("en-GB", {
      timeZone,
      dateStyle: "full",
    }).format(instant),
    time: new Intl.DateTimeFormat("en-GB", {
      timeZone,
      hourCycle: "h23",
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      timeZoneName: "short",
    }).format(instant),
  };
}
