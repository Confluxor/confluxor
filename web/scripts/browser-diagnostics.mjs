/** @param {{url:string,text:string}} message @param {string} missingPage @param {boolean} receivedExpected404 */
export function expectedMissingPageDiagnostic(
  message,
  missingPage,
  receivedExpected404,
) {
  return (
    receivedExpected404 &&
    message.url === missingPage &&
    /^Failed to load resource: the server responded with a status of 404 \(Not Found\)\.?$/.test(
      message.text,
    )
  );
}
