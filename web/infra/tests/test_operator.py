import hashlib
import importlib.util
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest import TestCase, mock

spec = importlib.util.spec_from_file_location("operate", Path(__file__).resolve().parents[1]/"tools/operate.py")
op = importlib.util.module_from_spec(spec)
spec.loader.exec_module(op)


class ApplicationTests(TestCase):
    def test_saved_plan_digest_and_backend_isolation(self):
        with TemporaryDirectory() as folder:
            plan = Path(folder)/"site.tfplan"
            plan.write_bytes(b"synthetic plan")
            args = SimpleNamespace(root="production", operation="apply", plan=plan,
                                   aws_account="111111111111", region="eu-west-2",
                                   state_bucket="synthetic-state", owner_approved_sha256="0"*64, key_enrollment=None)
            key_arn = "arn:aws:kms:eu-west-2:111111111111:key/01234567-89ab-cdef-0123-456789abcdef"
            with mock.patch.dict(op.os.environ, {"TFSTATE_KMS_KEY_ARN": key_arn}), mock.patch.object(op, "terraform") as invoke, mock.patch.object(op, "verify_bucket_owner") as owner, mock.patch.object(op, "require_website_session") as identity:
                with self.assertRaises(ValueError):
                    op.run(args)
                invoke.assert_not_called()
                owner.assert_not_called()
                identity.assert_not_called()
                args.owner_approved_sha256=hashlib.sha256(plan.read_bytes()).hexdigest()
                with mock.patch.object(op, "check_traffic_plan", return_value={"format_version": "1.2", "resource_changes": []}) as traffic:
                    op.run(args)
                    traffic.assert_called_once_with(op.ROOTS["production"], plan.resolve())
                self.assertEqual(invoke.call_args.args[-1], str(plan.resolve()))
                self.assertIn("apply",invoke.call_args.args)
                owner.assert_called_once_with(args)
                identity.assert_called_once_with(args.aws_account)
                self.assertIn("-backend-config=key=website/production.tfstate", op.backend(args))
                args.root = "zone"
                self.assertIn("-backend-config=key=website/zone.tfstate", op.backend(args))
                self.assertIn(f"-backend-config=kms_key_id={key_arn}", op.backend(args))
                for invalid in ("", key_arn.replace("eu-west-2","us-east-1"), key_arn.replace("111111111111","222222222222")):
                    with mock.patch.dict(op.os.environ, {"TFSTATE_KMS_KEY_ARN": invalid}), self.assertRaises(ValueError):
                        op.backend(args)
