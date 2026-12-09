"""Require exactly the registered unittest cases, all successful, with no skips."""
import argparse
from pathlib import Path
import sys
import unittest

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("expected", type=int)
    args = parser.parse_args()
    suite = unittest.defaultTestLoader.discover(str(args.directory.resolve()))
    result = unittest.TextTestRunner(verbosity=1).run(suite)
    if (not result.wasSuccessful() or result.testsRun != args.expected or result.skipped
            or result.expectedFailures or result.unexpectedSuccesses):
        sys.exit(f"Required {args.expected} successful mandatory cases, with zero omissions.")
