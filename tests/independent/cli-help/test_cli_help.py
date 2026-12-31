"""Offline black-box tests for the exact built Confluxor CLI, not a source script."""

import errno
import fcntl
from itertools import product
import json
import os
from pathlib import Path
import pty
import re
import select
import shlex
import socket
import struct
import subprocess
import tempfile
import termios
import time
from xml.sax.saxutils import escape
import unittest

DLL = Path(os.environ['CONFLUXOR_CLI']).resolve(strict=True)
ROOT = Path(__file__).resolve().parents[3]
MANAGED = ('--origin', 'https://127.0.0.1:1', '--workspace',
           'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', '--token-stdin', '--json')
UUID = '11111111-1111-4111-8111-111111111111'
OTHER = '22222222-2222-4222-8222-222222222222'
LEGACY_USAGE = (
    'confluxor local [--profile NAME] [--owner bootstrap] [--json] [command] | '
    'confluxor [--loopback-ca <public-ca.pem>] login <public-registration.json> [--issuer-ca <issuer-ca.pem>] | '
    'issuer-check <public-registration.json> [--issuer-ca <issuer-ca.pem>] | '
    '--loopback-ca <public-ca.pem> local-login <https-loopback-origin> [--owner bootstrap|exception] | '
    '--origin <https-origin> [--workspace <uuid>] --token-stdin [--json] <command> | help'
)
TOPICS = [(), ('local', '--profile', 'confluxor-production'), ('project',),
          ('workspace',), ('run', 'intent'), ('platform', 'finance'), ('report', 'self')]


def invoke(*args, width=72, cwd=None):
    env = dict(os.environ, HOME='/workspace', COLUMNS=str(width), TERM='dumb', NO_COLOR='1')
    return subprocess.run(['dotnet', str(DLL), *args], input=b'', capture_output=True,
                          cwd=cwd, env=env, timeout=5, check=False)


class HelpTests(unittest.TestCase):
    def check_help(self, result, width=72):
        self.assertEqual(result.returncode, 0, result)
        self.assertEqual(result.stderr, b'')
        text = result.stdout.decode()
        self.assertIn('Usage:', text)
        self.assertNotIn('HTTP\t', text)
        self.assertNotIn('\x1b', text)
        lines = text.splitlines()
        self.assertGreaterEqual(len(lines), 3)
        # Session examples are input records, not shell commands: they must
        # remain on one physical line even when wider than the terminal.
        session_examples = {block[0] for session, block in example_blocks(text) if session}
        self.assertLessEqual(max(len(line) for line in lines if line not in session_examples), width + 12)
        return text

    def test_widths_and_groups(self):
        for width in (72, 100):
            root = self.check_help(invoke('--help', width=width), width)
            self.assertEqual(root, self.check_help(invoke('help', width=width), width))
            self.assertEqual(root, self.check_help(invoke(width=width), width))
            for heading in ('Getting started', 'Everyday commands', 'Advanced and administration'):
                self.assertIn(heading, root)
            for topic in TOPICS[1:]:
                with self.subTest(topic=topic, width=width):
                    self.check_help(invoke(*topic, '--help', width=width), width)

    def test_group_usage_is_a_supported_help_lookup(self):
        cases = [
            (('project',), ('project',)),
            (('workspace',), ('workspace',)),
            (('platform', 'engineering'), ('platform', 'engineering')),
            (('local', '--profile', 'confluxor-production', 'run'), ('local', 'run')),
        ]
        for args, topic in cases:
            with self.subTest(args=args):
                text = self.check_help(invoke(*args, '--help'))
                self.assertIn(f"Usage: confluxor help {' '.join(topic)} [TOPIC ...]", text)
                self.assertEqual(text, self.check_help(invoke('help', *topic)))

    def test_group_guidance_uses_leading_help_for_variadic_commands(self):
        for topic in [('platform',), ('platform', 'allocation', 'metered'), ('local', 'platform')]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('For arguments and examples: confluxor help ' + ' '.join(topic) + ' SUBCOMMAND', text)
                self.assertNotIn('add --help for arguments and examples', text)
        for args in STOP_POLL_LITERAL:
            self.check_help(invoke('help', *MANAGED, *args))

    def run_with_terminal_width(self, args, width, *, stderr_only=False):
        env = dict(os.environ, HOME='/workspace', TERM='dumb', NO_COLOR='1')
        env.pop('COLUMNS', None)
        master, slave = pty.openpty()
        output = bytearray()
        try:
            fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, width, 0, 0))
            proc = subprocess.Popen(['dotnet', str(DLL), *args],
                                    stdin=subprocess.DEVNULL if stderr_only else slave,
                                    stdout=subprocess.PIPE if stderr_only else slave,
                                    stderr=slave, env=env)
            os.close(slave)
            slave = None
            try:
                deadline = time.monotonic() + 5
                while time.monotonic() < deadline:
                    if not select.select([master], [], [], max(0, deadline - time.monotonic()))[0]:
                        break
                    try:
                        data = os.read(master, 4096)
                    except OSError as error:
                        if error.errno != errno.EIO:
                            raise
                        break
                    if not data:
                        break
                    output.extend(data)
                stdout, _ = proc.communicate(timeout=1)
                return proc.returncode, stdout, bytes(output)
            finally:
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()
                if proc.stdout is not None:
                    proc.stdout.close()
        finally:
            os.close(master)
            if slave is not None:
                os.close(slave)

    def test_pseudo_terminal_uses_its_width_without_columns_or_input(self):
        width = 44
        args = ('local', '--profile', 'confluxor-production', '--help')
        code, _, output = self.run_with_terminal_width(args, width)
        self.assertEqual(code, 0, output)
        self.assertIn(b'Usage:', output)
        self.assertNotIn(b'HTTP\t', output)
        self.assertNotIn(b'\x1b', output)
        lines = output.decode().splitlines()
        self.assertLessEqual(max(map(len, lines)), width, lines)
        expected = self.check_help(invoke('local', '--profile', 'confluxor-production', '--help', width=width), width)
        self.assertEqual(lines, expected.splitlines())

    def test_diagnostic_help_uses_stderr_terminal_width_when_stdout_is_captured(self):
        width = 44
        args = ('login', 'not-read.json')
        code, stdout, diagnostic = self.run_with_terminal_width(args, width, stderr_only=True)
        self.assertEqual((code, stdout), (2, b''))
        lines = diagnostic.decode().splitlines()
        self.assertEqual(lines[0], 'Interactive login requires a terminal.')
        self.assertIn('Usage: confluxor', ' '.join(lines))
        rendered = lines[next(i for i, line in enumerate(lines) if line.startswith('Usage:')):]
        self.assertLessEqual(max(map(len, rendered)), width, rendered)
        self.assertEqual(lines, invoke(*args, width=width).stderr.decode().splitlines())

    def test_redirected_help_uses_default_width_without_columns(self):
        env = dict(os.environ, HOME='/workspace', TERM='dumb', NO_COLOR='1')
        env.pop('COLUMNS', None)
        for args in [('local', '--help'), ('login', 'not-read.json')]:
            with self.subTest(args=args):
                captured = subprocess.run(['dotnet', str(DLL), *args], input=b'', capture_output=True,
                                          env=env, timeout=5, check=False)
                expected = invoke(*args, width=80)
                self.assertEqual((captured.returncode, captured.stdout, captured.stderr),
                                 (expected.returncode, expected.stdout, expected.stderr))

    def test_managed_help_and_preflight_do_not_read_stdin_or_connect(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
            listener.bind(('127.0.0.1', 0))
            listener.listen()
            origin = f'https://127.0.0.1:{listener.getsockname()[1]}'
            managed = ('--origin', origin, *MANAGED[2:])
            malformed_scope = (*managed[:3], 'not-a-workspace', *managed[4:])
            full = (*managed, 'task', 'show', UUID, '--poll', '1')
            cases = [
                ((*full, '--help'), 0, None, None, None),
                (('help', *full), 0, None, None, None),
                ((*malformed_scope, 'task', 'show', UUID), 5, 'workspace-denied', 0, 'task show TASK'),
                ((*managed, 'task', 'show'), 2, 'invalid-command', 400, 'task show TASK'),
                ((*managed, 'task', 'show', 'bad-id'), 2, 'invalid-command', 400, 'task show TASK'),
                ((*managed, 'project', 'list', '--limit', '101'), 2, 'invalid-pagination', 400, 'project list'),
                ((*managed, 'platform', 'ceiling', UUID, OTHER, '0', '.5'),
                 2, 'unavailable-or-invalid-input', 503, 'platform ceiling OPERATION ACCOUNT'),
            ]
            env = dict(os.environ, HOME='/workspace', COLUMNS='72', TERM='dumb', NO_COLOR='1',
                       NO_PROXY='127.0.0.1', no_proxy='127.0.0.1')
            for args, expected_exit, status, http, syntax in cases:
                with self.subTest(args=args):
                    with subprocess.Popen(['dotnet', str(DLL), *args], stdin=subprocess.PIPE,
                                          stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env) as proc:
                        try:
                            # communicate() would close stdin before waiting. Keep
                            # it open and empty until the child has actually exited.
                            code = proc.wait(timeout=5)
                            result = subprocess.CompletedProcess(args, code, proc.stdout.read(), proc.stderr.read())
                            self.assertFalse(proc.stdin.closed)
                            self.assertFalse(select.select([listener], [], [], 0)[0],
                                             'Help or preflight attempted a loopback connection')
                            self.assertEqual(code, expected_exit, result)
                            if status is None:
                                self.check_help(result)
                            else:
                                self.assertEqual(json.loads(result.stdout), envelope(status, http))
                                diagnostic = ' '.join(result.stderr.decode().split())
                                self.assertIn('Usage:', diagnostic)
                                self.assertIn(syntax, diagnostic)
                                if status == 'workspace-denied':
                                    self.assertIn('Correct --workspace', diagnostic)
                        finally:
                            if proc.poll() is None:
                                proc.kill()
                                proc.wait()

    def test_launch_options_are_lexical(self):
        for args in [
            ('local', '--profile', 'help', '--json', '-h'),
            ('local', '--profile', 'confluxor-production', '--owner', 'bootstrap', '--json', 'bootstrap', 'status', '--help'),
            ('help', 'local', '--profile', 'confluxor-production', 'bootstrap', 'status'),
            (*MANAGED, 'project', 'list', '--limit', '2', '--poll', '3', '--help'),
            ('--loopback-ca', '/nonexistent.pem', *MANAGED, 'report', 'self', '2026-12-14', '-h'),
            ('issuer-check', '/nonexistent.json', '--issuer-ca', '/nonexistent.pem', '--help'),
        ]:
            with self.subTest(args=args):
                self.check_help(invoke(*args))
        result = invoke('login', '--help')
        self.assertEqual(result.returncode, 2, result)
        self.assertIn(b'Interactive login requires a terminal.', result.stderr)
        self.assertNotIn(b'Usage:', result.stdout)
        for args in [('source', 'status', UUID, 'help'), ('source', 'status', UUID, '--json'),
                     ('run', 'intent', UUID, OTHER, '1', 'Analyze', UUID, 'prompt', '--help')]:
            with self.subTest(args=args):
                result = invoke(*MANAGED, *args)
                self.assertNotEqual(result.returncode, 0)
                self.assertNotIn(b'Usage:', result.stdout)
                self.assertNotIn(b'invalid-command', result.stdout)

    def test_opaque_markers_keep_the_same_error_as_ordinary_operands(self):
        cases = [
            (('source', 'status', 'bad-id'), 'backlog', ()),
            (('source', 'status', 'bad-id'), 'backlog', ('--poll', '1')),
            (('questions', 'answer', 'bad-id'), 'answer.json', ()),
            (('run', 'intent', 'bad-id', OTHER, '1', 'Analyze', UUID, 'prompt'), 'prompt.txt', ()),
        ]
        for prefix, ordinary, suffix in cases:
            baseline = invoke(*MANAGED, *prefix, ordinary, *suffix)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
            for marker in ('help', '--help', '-h'):
                with self.subTest(prefix=prefix, suffix=suffix, marker=marker):
                    literal = invoke(*MANAGED, *prefix, marker, *suffix)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        for topic in [('source', 'status'), ('questions', 'answer'), ('run', 'intent')]:
            with self.subTest(topic=topic):
                self.check_help(invoke(*MANAGED, *topic, '--help'))

    def test_extra_operand_cannot_replace_help_shaped_container(self):
        prefix = (*MANAGED, 'source', 'status', UUID)
        baseline = invoke(*prefix, 'ordinary-container', 'backlog')
        self.assertEqual(baseline.returncode, 2, baseline)
        self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
        self.assertIn(b'Usage:', baseline.stderr)
        for marker in ('help', '--help', '-h'):
            with self.subTest(marker=marker):
                literal = invoke(*prefix, marker, 'backlog')
                self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                 (baseline.returncode, baseline.stdout, baseline.stderr))
                self.check_help(invoke(*prefix, 'backlog', marker))
                self.check_help(invoke(*prefix, marker, '--help'))

    def test_issuer_check_takes_literal_registration_paths(self):
        with tempfile.TemporaryDirectory(prefix='confluxor-issuer-paths-') as directory:
            for name in ('--help', '--'):
                with self.subTest(name=name):
                    self.assertFalse((Path(directory) / name).exists())
                    result = invoke('issuer-check', name, cwd=directory)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertIn(b'Client operation failed. No credential or protocol details were logged.',
                                  result.stdout + result.stderr)
                    self.assertNotIn(b'Unknown help topic', result.stderr)
                    self.assertNotIn(b'Usage:', result.stdout)
                    self.assertIn(b'Usage: confluxor issuer-check', result.stderr)
                    self.check_help(invoke('help', 'issuer-check', name, cwd=directory))

    def test_complete_help_rejects_empty_file_operands_without_opening_paths(self):
        prompt = ('run', 'intent', UUID, OTHER, '1', 'Analyze', THIRD, 'prompt')
        answer = ('questions', 'answer', UUID)
        outcome = ('report', 'outcome', UUID)
        cases = [
            ((launcher,), None, launcher) for launcher in ('issuer-check', 'login')
        ] + [
            ((launcher, 'missing.json', '--issuer-ca'), None, launcher)
            for launcher in ('issuer-check', 'login')
        ] + [
            ((*MANAGED, *prompt), None, 'run intent'),
            ((*MANAGED, *answer), None, 'questions answer'),
            (outcome, None, 'report outcome'),
            (('--loopback-ca',), ('login', 'missing.json'), 'login'),
            (('--loopback-ca',), ('local-login', 'https://127.0.0.1:8443'), 'local-login'),
            (('--loopback-ca',), (*MANAGED, 'workspace', 'list'), 'workspace list'),
            (('--loopback-ca',), (*MANAGED, 'run', 'export-intent', UUID), 'run export-intent'),
        ]
        with tempfile.TemporaryDirectory(prefix='confluxor-help-empty-path-') as directory:
            for prefix, suffix, syntax in cases:
                empty = (*prefix, '', *(suffix or ()))
                for args in [('help', *empty), (*empty, '--help')]:
                    with self.subTest(args=args):
                        result = invoke(*args, cwd=directory)
                        self.assertEqual((result.returncode, result.stdout), (2, b''))
                        diagnostic = b' '.join(result.stderr.split())
                        self.assertIn(b'Usage:', diagnostic)
                        self.assertIn(syntax.encode(), diagnostic)
                        if suffix is not None:
                            self.assertIn(b'nonempty PEM path after --loopback-ca', diagnostic)
                for filename in ('missing.pem', '--help'):
                    path = Path(directory).resolve() / filename
                    self.assertFalse(path.exists())
                    if suffix is None:
                        # Registration, issuer CA and command files allow relative paths.
                        self.check_help(invoke('help', *prefix, filename, cwd=directory))
                        continue
                    relative = (*prefix, filename, *suffix)
                    absolute = (*prefix, str(path), *suffix)
                    for args in [('help', *relative), (*relative, '--help')]:
                        with self.subTest(args=args):
                            result = invoke(*args, cwd=directory)
                            self.assertEqual((result.returncode, result.stdout), (2, b''))
                            diagnostic = b' '.join(result.stderr.split())
                            self.assertIn(b'Supply an absolute PEM path after --loopback-ca.', diagnostic)
                            self.assertIn(b'Usage:', diagnostic)
                            self.assertIn(syntax.encode(), diagnostic)
                    self.check_help(invoke('help', *absolute, cwd=directory))
                    self.check_help(invoke(*absolute, '--help', cwd=directory))
            for command in (prompt, answer):
                ordinary = invoke(*MANAGED, *command, '', '--poll', '2', cwd=directory)
                self.assertEqual(ordinary.returncode, 2, ordinary)
                self.assertIn(b'Credential input unavailable.', ordinary.stderr)
            ordinary = invoke(*MANAGED, *outcome, '', cwd=directory)
            self.assertEqual(ordinary.returncode, 5, ordinary)
            self.assertEqual(json.loads(ordinary.stdout), envelope('interactive-outcome-confirmation-required', 403))

    def test_extra_operand_cannot_replace_fixed_provider_alias(self):
        for verb in ('models', 'models-receipt', 'model-qualification'):
            with self.subTest(verb=verb):
                prefix = (*MANAGED, 'platform', verb)
                baseline = invoke(*prefix, 'example-provider', 'demo')
                self.assertEqual(baseline.returncode, 2, baseline)
                self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
                self.assertIn(b'Usage:', baseline.stderr)
                literal = invoke(*prefix, 'help', 'demo')
                self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                 (baseline.returncode, baseline.stdout, baseline.stderr))
                contextual = self.check_help(invoke(*prefix, '--help'))
                self.assertEqual(contextual, self.check_help(invoke(*prefix, '-h')))
                self.assertEqual(contextual, self.check_help(invoke('help', 'platform', verb, 'help')))
                self.assertEqual(contextual, self.check_help(invoke('help', *prefix, 'help')))

    def test_malformed_issuer_ca_operand_does_not_request_help(self):
        with tempfile.TemporaryDirectory(prefix='confluxor-issuer-ca-') as directory:
            prefix = ('issuer-check', 'registration.json', '--issuer-ca')
            baseline = invoke(*prefix, 'issuer.pem', 'extra.pem', cwd=directory)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(baseline.stdout, b'')
            self.assertIn(b'Supply the required arguments', baseline.stderr)
            self.assertIn(b'Usage: confluxor issuer-check', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(marker=marker):
                    literal = invoke(*prefix, marker, 'extra.pem', cwd=directory)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
            self.check_help(invoke(*prefix, '--help', '-h', cwd=directory))

    def test_pagination_values_are_not_help_markers(self):
        prefix = (*MANAGED, 'project', 'list', '--limit')
        baseline = invoke(*prefix, 'bogus')
        self.assertEqual(baseline.returncode, 2, baseline)
        self.assertEqual(json.loads(baseline.stdout), envelope('invalid-pagination', 400))
        self.assertIn(b'Usage:', baseline.stderr)
        for marker in ('help', '--help', '-h'):
            with self.subTest(marker=marker):
                literal = invoke(*prefix, marker)
                self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                 (baseline.returncode, baseline.stdout, baseline.stderr))
                self.check_help(invoke(*prefix, '1', marker))

    def test_optional_operands_cannot_be_replaced_by_later_tokens(self):
        expiry = '2027-01-01T00:00:00Z'
        cases = [
            (('observe', 'run', UUID, OTHER), '1', 'invalid-command', 400),
            (('observe', 'exception-history', UUID, OTHER),
             f'0.1.{THIRD.replace("-", "")}.0', 'invalid-command', 400),
            (('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'active'),
             expiry, 'unavailable-or-invalid-input', 503),
            ((*GOV[:-1], 'active'), expiry, 'unavailable-or-invalid-input', 503),
        ]
        for (command, value, status, http), poll in product(cases, ((), ('--poll', '1'))):
            prefix = (*MANAGED, *command)
            baseline = invoke(*prefix, 'bogus', value, *poll)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope(status, http))
            valid = (*prefix, value, *poll)
            self.check_help(invoke('help', *valid))
            for marker in ('help', '--help', '-h'):
                with self.subTest(command=command, poll=poll, marker=marker):
                    literal = invoke(*prefix, marker, value, *poll)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
                    self.check_help(invoke(*MANAGED, *command[:2], marker))
                    self.check_help(invoke(*valid, marker))

    def test_optional_operands_remain_literal_before_invalid_pagination(self):
        expiry = '2027-01-01T00:00:00Z'
        cases = [
            (('observe', 'run', UUID, OTHER), '1'),
            (('observe', 'exception-history', UUID, OTHER), f'0.1.{THIRD.replace("-", "")}.0'),
            (('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'active'), expiry),
            ((*GOV[:-1], 'active'), expiry),
        ]
        for command, valid_operand in cases:
            prefix = (*MANAGED, *command)
            for suffix in [('--limit', '1'), ('--limit', '1', '--poll', '1')]:
                baseline = invoke(*prefix, 'bogus', *suffix)
                self.assertEqual(baseline.returncode, 2, baseline)
                self.assertEqual(json.loads(baseline.stdout), envelope('invalid-pagination', 400))
                self.assertIn(b'Usage:', baseline.stderr)
                self.assertNotIn(b'Unknown help topic', baseline.stderr)
                for marker in ('help', '--help', '-h'):
                    with self.subTest(command=command, suffix=suffix, marker=marker):
                        literal = invoke(*prefix, marker, *suffix)
                        self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                         (baseline.returncode, baseline.stdout, baseline.stderr))
            self.check_help(invoke(*MANAGED, *command[:2], '--help'))
            without_expiry = (*MANAGED, *GOV) if command[:2] == GOV[:2] else prefix
            self.check_help(invoke(*without_expiry, '--help'))
            self.check_help(invoke(*prefix, valid_operand, '--poll', '1', '--help'))

    def test_governance_help_describes_required_active_expiry(self):
        topic = GOV[:2]
        text = ' '.join(self.check_help(invoke('help', *topic)).split())
        self.assertIn('active requires EXPIRES_UTC; withdrawn must omit it.', text)
        active = (*MANAGED, *GOV[:-1], 'active')
        ordinary = invoke(*active)
        self.assertEqual(ordinary.returncode, 2, ordinary)
        self.assertEqual(json.loads(ordinary.stdout), envelope('unavailable-or-invalid-input', 503))
        explicit = invoke('help', *active)
        self.assertEqual((explicit.returncode, explicit.stdout), (2, b''))
        self.assertIn(b'Usage:', explicit.stderr)
        self.check_help(invoke('help', *MANAGED, *GOV))
        self.check_help(invoke('help', *active, '2027-01-01T00:00:00Z'))

    def test_misplaced_option_values_are_not_help_markers(self):
        for option in ('--poll', '--limit', '--after', '--after-version', '--before'):
            command = ('task', 'list') if option == '--poll' else ('project', 'list')
            prefix = (*MANAGED, *command, option)
            baseline = invoke(*prefix, 'bogus', 'extra')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(option=option, marker=marker):
                    literal = invoke(*prefix, marker, 'extra')
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_option_values_before_command_group_are_not_help(self):
        for flag, command in [('--poll', 'task'), *[(flag, 'project') for flag in PAGE_VALUES]]:
            baseline = invoke(*MANAGED, flag, 'bogus', command, 'list')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(flag=flag, marker=marker):
                    literal = invoke(*MANAGED, flag, marker, command, 'list')
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        self.check_help(invoke(*MANAGED, '--help'))

    def test_pagination_values_between_group_and_verb_are_not_help(self):
        for group, flag in product(('project', 'workspace'),
                                   ('--limit', '--after', '--after-version', '--before')):
            prefix = (*MANAGED, group, flag)
            baseline = invoke(*prefix, 'bogus', 'list')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(group=group, flag=flag, marker=marker):
                    literal = invoke(*prefix, marker, 'list')
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
                    self.assertEqual(self.check_help(invoke(group, marker, 'list')),
                                     self.check_help(invoke('help', group, 'list')))

    def test_pagination_flag_names_can_be_opaque_operands(self):
        for flag, marker in product(('--limit', '--after', '--after-version', '--before'),
                                    ('help', '--help', '-h')):
            for topic in [('source', 'status'), ('questions', 'answer'), ('report', 'outcome')]:
                with self.subTest(flag=flag, marker=marker, topic=topic):
                    command = (*topic, UUID, flag)
                    if topic == ('report', 'outcome'):
                        result = invoke(*MANAGED, *command, marker)
                        self.assertEqual(result.returncode, 2, result)
                        self.assertEqual(result.stdout, b'')
                        diagnostic = b' '.join(result.stderr.split())
                        self.assertIn(b'Run report outcome inside a terminal session', diagnostic)
                        self.assertIn(b'Usage: report outcome', diagnostic)
                        self.check_help(invoke(*command, marker))
                    else:
                        text = self.check_help(invoke(*MANAGED, *command, marker))
                        self.assertEqual(text, self.check_help(invoke('help', *MANAGED, *command)))

    def test_history_run_operand_cannot_disappear_before_options(self):
        prefix = (*MANAGED, 'run', 'history', UUID)
        for suffix, status in [(('--limit', '1'), 'invalid-command'),
                               (('--after-version', '0', '--limit', '1'), 'invalid-command'),
                               (('--limit', '1', '--poll', '1'), 'invalid-command'),
                               (('--after', UUID), 'invalid-pagination')]:
            baseline = invoke(*prefix, 'bogus', *suffix)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope(status, 400))
            for marker in ('help', '--help', '-h'):
                with self.subTest(suffix=suffix, marker=marker):
                    literal = invoke(*prefix, marker, *suffix)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        for tail in [('--after', UUID, '--limit', '1'),
                     (OTHER, '--after-version', '0', '--limit', '1', '--poll', '1')]:
            with self.subTest(tail=tail):
                leading = self.check_help(invoke('help', *prefix, *tail))
                self.assertEqual(leading, self.check_help(invoke(*prefix, *tail, '--help')))
        self.check_help(invoke(*prefix, '--help'))

    def test_poll_values_are_not_help_markers(self):
        for command in [('task', 'list'), ('task', 'list', '--limit', '1')]:
            prefix = (*MANAGED, *command, '--poll')
            baseline = invoke(*prefix, 'bogus')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-command', 400))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(command=command, marker=marker):
                    literal = invoke(*prefix, marker)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
            self.check_help(invoke(*prefix, '1', '--help'))

        # Here the first --poll is the required source container, not an option.
        source = (*MANAGED, 'source', 'status', UUID, '--poll')
        self.check_help(invoke(*source, '--help'))
        self.check_help(invoke(*source, '--poll', '1', '--help'))
        self.check_help(invoke('help', *source))

    def test_poll_values_remain_literal_before_trailing_pagination(self):
        prefix = (*MANAGED, 'task', 'list', '--poll')
        for suffix in [('--limit', '1'), ('--after', UUID, '--limit', '1')]:
            baseline = invoke(*prefix, 'bogus', *suffix)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('invalid-pagination', 400))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(suffix=suffix, marker=marker):
                    literal = invoke(*prefix, marker, *suffix)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_poll_values_remain_literal_after_malformed_positionals(self):
        for command in [('task', 'list', 'extra'), ('task', 'show', 'bad-id', 'extra'),
                        ('source', 'status', UUID, '--poll')]:
            prefix = (*MANAGED, *command, '--poll')
            for suffix, status in [((), 'invalid-command'), (('--limit', '1'), 'invalid-pagination')]:
                baseline = invoke(*prefix, 'bogus', *suffix)
                self.assertEqual(baseline.returncode, 2, baseline)
                self.assertEqual(json.loads(baseline.stdout), envelope(status, 400))
                self.assertIn(b'Usage:', baseline.stderr)
                self.assertNotIn(b'Unknown help topic', baseline.stderr)
                for marker in ('help', '--help', '-h'):
                    with self.subTest(command=command, suffix=suffix, marker=marker):
                        literal = invoke(*prefix, marker, *suffix)
                        self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                         (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_registration_help_documents_file_contract_without_opening_it(self):
        fields = ('origin, issuer, discovery, authorizationEndpoint, tokenEndpoint, '
                  'clientId, redirectUri, resourceParameter, resource, and scope.')
        with tempfile.TemporaryDirectory(prefix='confluxor-registration-help-') as directory:
            filename = 'missing-registration.json'
            self.assertFalse((Path(directory) / filename).exists())
            for launcher in ('login', 'issuer-check'):
                with self.subTest(launcher=launcher):
                    text = self.check_help(invoke('help', launcher, filename, cwd=directory))
                    self.assertEqual(text, self.check_help(invoke(launcher, filename, '--help', cwd=directory)))
                    guidance = ' '.join(text.split())
                    self.assertIn('1–16384 bytes', guidance)
                    self.assertIn('one JSON object with exactly these case-sensitive string fields, each present once: '
                                  + fields, guidance)
                    self.assertIn('Do not put access tokens or client secrets in this file.', guidance)

    def test_redirected_login_shows_login_usage(self):
        for prefix in [(), ('--loopback-ca', 'not-read.pem')]:
            with self.subTest(prefix=prefix):
                result = invoke(*prefix, 'login', 'not-read.json', '--issuer-ca', 'not-read.pem')
                self.assertEqual(result.returncode, 2, result)
                self.assertIn(b'Interactive login requires a terminal.', result.stderr)
                stderr = b' '.join(result.stderr.split())
                self.assertIn(b'Usage: confluxor [--loopback-ca PEM] login REGISTRATION [--issuer-ca PEM]', stderr)
                self.assertNotIn(b'Getting started', stderr)

    def test_default_local_profile_must_be_selected_by_omitting_the_flag(self):
        text = ' '.join(self.check_help(invoke('local', '--help')).split())
        self.assertIn('The name default is reserved and cannot be passed explicitly.', text)
        self.assertIn('Omit --profile to select the default installation.', text)
        for args in [('local', '--profile', 'default', '--help'),
                     ('help', 'local', '--profile', 'default', 'task', 'show')]:
            with self.subTest(args=args):
                result = invoke(*args)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertIn(b'Supply a valid named local profile, or omit --profile for the default.', result.stderr)
                self.assertIn(b'Usage:', result.stderr)

    def test_invalid_local_profile_does_not_turn_operands_into_help(self):
        command = ('local', '--profile', 'Not-a-profile', '--json', 'source', 'status', UUID)
        ordinary = invoke(*command, 'backlog')
        self.assertEqual(ordinary.returncode, 2, ordinary)
        self.assertEqual(json.loads(ordinary.stdout), envelope('invalid-or-unavailable', 0))
        self.assertIn(b'Check that the selected profile is prepared and its Worker is running.', ordinary.stderr)
        for operand in ('help', '--help', '-h'):
            with self.subTest(operand=operand):
                literal = invoke(*command, operand)
                self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                 (ordinary.returncode, ordinary.stdout, ordinary.stderr))
        help_result = invoke('help', *command, 'backlog')
        self.assertEqual(help_result.returncode, 2, help_result)
        self.assertEqual(help_result.stdout, b'')
        self.assertIn(b'Supply a valid named local profile', help_result.stderr)
        self.assertIn(b'Usage:', help_result.stderr)

    def test_invalid_profile_keeps_primary_failure_separate_from_guidance(self):
        primary = b'Client operation failed. No credential or protocol details were logged.'
        guidance = b'Check that the selected profile is prepared and its Worker is running.'
        for flags in ((), ('--json',)):
            with self.subTest(flags=flags):
                result = invoke('local', '--profile', 'Not-a-profile', *flags, 'task', 'show', UUID)
                self.assertEqual(result.returncode, 2, result)
                if flags:
                    self.assertEqual(json.loads(result.stdout), envelope('invalid-or-unavailable', 0))
                else:
                    self.assertEqual(result.stdout, b'')
                    self.assertEqual(result.stderr.splitlines()[0], primary)
                self.assertIn(guidance, result.stderr.splitlines())
                self.assertIn(b'Usage: confluxor local [--profile NAME] [--json] task show TASK',
                              b' '.join(result.stderr.split()))
                self.assertNotIn(guidance, result.stdout)

    def test_invalid_topics_and_arguments(self):
        cases = [
            ('definitely-unknown',), ('local', '--profile'), ('help', 'project', 'list', '--bogus'),
            ('local', '--profile', 'missing-profile', 'project', 'invalid'),
            ('local', '--profile', 'missing-profile', 'task', 'show'),
            ('local', '--profile', 'missing-profile', 'task', 'show', 'not-a-guid'),
            ('platform', 'provider-config', '--bogus', '--help'),
            ('report', 'self', '2026-12-15', '--help'),
            (*MANAGED[:4], 'project', 'list', '--help'),
            ('local',),
        ]
        for args in cases:
            with self.subTest(args=args):
                result = invoke(*args)
                self.assertEqual(result.returncode, 2, result)
                self.assertIn(b'Usage:', result.stderr)
                self.assertNotIn(b'LocalSignIn', result.stderr)

    def test_required_ceiling_operand_preserves_encoder_error(self):
        topic = ('platform', 'ceiling')
        prefix = (*MANAGED, *topic, UUID, OTHER, '0')
        for suffix in ((), ('--poll', '1')):
            baseline = invoke(*prefix, 'not-a-ceiling', *suffix)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
            self.assertIn(b'Usage:', baseline.stderr)
            self.assertNotIn(b'Unknown help topic', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(marker=marker, suffix=suffix):
                    literal = invoke(*prefix, marker, *suffix)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
                    self.check_help(invoke(*prefix, '10.25', *suffix, marker))
        for marker in ('help', '--help', '-h'):
            self.check_help(invoke(*MANAGED, *topic, marker))

    def test_allocation_action_markers_stay_literal_before_suffixes(self):
        cases = [(('--poll', '1'), 'unavailable-or-invalid-input', 503),
                 *((((flag, value), 'invalid-pagination', 400)
                    for flag, value in PAGE_VALUES.items())),
                 (('--limit', '1', '--poll', '1'), 'invalid-pagination', 400)]
        for ledger in ('metered', 'prepaid'):
            topic = ('platform', 'allocation', ledger)
            prefix = (*MANAGED, *topic)
            for suffix, status, http in cases:
                baseline = invoke(*prefix, 'bogus', *suffix)
                self.assertEqual(baseline.returncode, 2, baseline)
                self.assertEqual(json.loads(baseline.stdout), envelope(status, http))
                self.assertIn(b'Usage:', baseline.stderr)
                self.assertNotIn(b'Unknown help topic', baseline.stderr)
                for marker in ('help', '--help', '-h'):
                    with self.subTest(ledger=ledger, suffix=suffix, marker=marker):
                        literal = invoke(*prefix, marker, *suffix)
                        self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                         (baseline.returncode, baseline.stdout, baseline.stderr))
            expected = self.check_help(invoke('help', *topic))
            for marker in ('help', '--help', '-h'):
                with self.subTest(ledger=ledger, help_marker=marker):
                    self.assertEqual(expected, self.check_help(invoke(*prefix, marker)))
                    self.assertEqual(expected, self.check_help(invoke(*prefix, '--poll', '1', marker)))

    def test_extra_tokens_do_not_shift_into_required_slots(self):
        allocation = ('platform', 'allocation')
        intent = ('run', 'intent', UUID, OTHER, '1', 'Analyze', THIRD)
        cases = [
            (('task', 'show'), (UUID,), 'invalid-command', 400),
            (('platform', 'models'), ('demo',), 'invalid-command', 400),
            (('platform', 'models-receipt'), ('demo',), 'invalid-command', 400),
            (('platform', 'model-qualification'), ('demo',), 'invalid-command', 400),
            ((*allocation, 'metered'), ('create', UUID, '0', OTHER, '1'), 'unavailable-or-invalid-input', 503),
            ((*allocation, 'prepaid'), ('transfer', UUID, '0', OTHER, THIRD, '1'), 'unavailable-or-invalid-input', 503),
            ((*allocation, 'prepaid'), ('reverse', UUID, '0', '1'), 'unavailable-or-invalid-input', 503),
            (intent, ('prompt', 'not-read.txt'), 'invalid-command', 400),
            (intent, ('task', UUID, 'rev-1'), 'invalid-command', 400),
        ]
        for prefix, suffix, status, http in cases:
            baseline = invoke(*MANAGED, *prefix, 'bogus!', *suffix)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope(status, http))
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(prefix=prefix, suffix=suffix, marker=marker):
                    literal = invoke(*MANAGED, *prefix, marker, *suffix)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
            self.check_help(invoke(*MANAGED, *prefix, *suffix, '--help'))
        for topic in [('task', 'show'), (*allocation, 'metered'), ('run', 'intent')]:
            self.check_help(invoke(*MANAGED, *topic, '--help'))
        for group in ('workspace', 'project'):
            self.assertEqual(self.check_help(invoke(group, '--help', 'list')),
                             self.check_help(invoke('help', group, 'list')))

    def test_invalid_inline_help_uses_leaf_after_marker(self):
        for group, marker in product(('project', 'workspace'), ('help', '--help', '-h')):
            with self.subTest(group=group, marker=marker):
                result = invoke(group, marker, 'list', '--bogus')
                self.assertEqual(result.returncode, 2, result)
                self.assertEqual(result.stdout, b'')
                self.assertIn(b'Unknown help topic or invalid arguments', result.stderr)
                self.assertIn(f'Usage: confluxor local [--profile NAME] [--json] {group} list'.encode(),
                              b' '.join(result.stderr.split()))
                self.assertNotIn(f'Usage: confluxor help {group} [TOPIC ...]'.encode(), result.stderr)

    def test_required_operands_cannot_be_replaced_by_variadic_tail(self):
        routing = ('workspace', 'restrict-routing', UUID, '0', SHA)
        plan = ('platform', 'plan', SHA)
        stage = ('platform', 'stage', UUID, '0', SHA)
        cases = [
            (routing, ('0', '-', '-')),
            ((*routing, '0'), ('-', '-')),
            ((*routing, '0', '-'), ('-',)),
            (plan, ('enabled', 'disabled', 'disabled')),
            ((*stage, 'enabled', 'disabled'), ('disabled', 'demo')),
        ]
        for (prefix, suffix), poll in product(cases, ((), ('--poll', '1'))):
            baseline = invoke(*MANAGED, *prefix, 'bogus', *suffix, *poll)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
            self.assertIn(b'Usage:', baseline.stderr)
            self.assertNotIn(b'Unknown help topic', baseline.stderr)
            self.check_help(invoke('help', *MANAGED, *prefix, *suffix, *poll))
            self.check_help(invoke(*MANAGED, *prefix[:2], '--help'))
            for marker in ('help', '--help', '-h'):
                with self.subTest(prefix=prefix, suffix=suffix, poll=poll, marker=marker):
                    literal = invoke(*MANAGED, *prefix, marker, *suffix, *poll)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_machine_error_envelopes(self):
        cases = [
            (('project', 'list', '--limit', '101'), 'invalid-pagination', 400, 2),
            (('observe', 'run-governance', UUID, OTHER, '--limit', '26'), 'invalid-pagination', 400, 2),
            (('run', 'history', UUID, OTHER, '--after', UUID), 'invalid-pagination', 400, 2),
            (('task', 'show', 'bad-id'), 'invalid-command', 400, 2),
            (('platform', 'allocation', 'metered', 'create', UUID, '0', OTHER, '0'), 'unavailable-or-invalid-input', 503, 2),
            (('platform', 'allocation', 'prepaid', 'transfer', UUID, '0', OTHER, OTHER, '1'), 'unavailable-or-invalid-input', 503, 2),
            (('platform', 'allocation', 'metered', 'reverse', UUID, '0', '0'), 'unavailable-or-invalid-input', 503, 2),
            (('platform', 'plan', 'a' * 64, 'enabled', 'disabled', 'disabled', 'bad!'), 'unavailable-or-invalid-input', 503, 2),
            (('platform', 'stage', UUID, '0', 'a' * 64, 'enabled', 'disabled', 'disabled', 'bad!'), 'unavailable-or-invalid-input', 503, 2),
            *PARSER_ERRORS,
            (('run', 'cancel', UUID, OTHER, '--poll', '2'), 'invalid-poll', 400, 2),
            (('candidate', 'approve', UUID, OTHER), 'interactive-approval-required', 403, 5),
            (('report', 'outcome', UUID, 'missing.json'), 'interactive-outcome-confirmation-required', 403, 5),
        ]
        # The invalid workspace and empty stdin must not mask these command errors.
        managed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
        for args, status, http, code in cases:
            with self.subTest(args=args):
                result = invoke(*managed, *args)
                self.assertEqual(result.returncode, code, result)
                self.assertEqual(json.loads(result.stdout), dict(version=1, status=status, httpStatus=http, data=None))
                self.assertIn(b'Usage:', result.stderr)

    def test_managed_confirmation_precedes_workspace_errors(self):
        unscoped = (*MANAGED[:2], *MANAGED[4:])
        malformed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
        cases = [
            (('candidate', 'approve', UUID, OTHER), 'interactive-approval-required'),
            (('run', 'apply-intent', UUID, SHA.upper()), 'interactive-approval-required'),
            (('report', 'outcome', UUID, 'not-read.json'), 'interactive-outcome-confirmation-required'),
        ]
        for args, status in cases:
            for prefix, diagnostic in [(unscoped, b'--workspace'), (malformed, b'workspace UUID')]:
                with self.subTest(args=args, prefix=prefix):
                    result = invoke(*prefix, *args)
                    self.assertEqual(result.returncode, 5, result)
                    self.assertEqual(json.loads(result.stdout), envelope(status, 403))
                    self.assertIn(b'Usage:', result.stderr)
                    help_result = invoke('help', *prefix, *args)
                    self.assertEqual(help_result.returncode, 2, help_result)
                    self.assertEqual(help_result.stdout, b'')
                    self.assertIn(diagnostic, help_result.stderr)
                    self.assertIn(b'Usage:', help_result.stderr)
            topic = args[:2]
            self.check_help(invoke('help', *topic))
            self.check_help(invoke(*MANAGED, *topic, '--help'))
            self.check_help(invoke('help', *MANAGED, *topic))
            ordinary = invoke(*MANAGED, *args)
            self.assertEqual(ordinary.returncode, 5, ordinary)
            self.assertEqual(json.loads(ordinary.stdout), envelope(status, 403))
            self.assertIn(b'Usage:', ordinary.stderr)
            for vector in ((*MANAGED, *args, '--help'), (*MANAGED, *args, '-h'),
                           ('help', *MANAGED, *args)):
                with self.subTest(vector=vector):
                    result = invoke(*vector)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertEqual(result.stdout, b'')
                    diagnostic = b' '.join(result.stderr.split())
                    self.assertIn(f"Run {' '.join(topic)} inside a terminal session".encode(), diagnostic)
                    self.assertIn(b'Usage: ' + ' '.join(topic).encode(), diagnostic)

    def test_local_confirmation_requires_an_interactive_session_for_complete_help_targets(self):
        prefix = ('local', '--profile', 'missing-profile', '--json')
        cases = [
            (('candidate', 'approve', UUID, OTHER), 'interactive-approval-required'),
            (('run', 'apply-intent', UUID, SHA.upper()), 'interactive-approval-required'),
            (('report', 'outcome', UUID, 'not-read.json'), 'interactive-outcome-confirmation-required'),
        ]
        for args, status in cases:
            topic = args[:2]
            with self.subTest(topic=topic):
                ordinary = invoke(*prefix, *args)
                self.assertEqual(ordinary.returncode, 5, ordinary)
                self.assertEqual(json.loads(ordinary.stdout), envelope(status, 403))
                self.assertIn(b'Usage:', ordinary.stderr)
            for marker in ('--help', '-h', 'help'):
                lookup = ('help', *prefix) if marker == 'help' else prefix
                suffix = () if marker == 'help' else (marker,)
                with self.subTest(topic=topic, marker=marker):
                    self.check_help(invoke(*lookup, *topic, *suffix))
                    result = invoke(*lookup, *args, *suffix)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertEqual(result.stdout, b'')
                    diagnostic = ' '.join(result.stderr.decode().split())
                    self.assertIn(f"Run {' '.join(topic)} inside a terminal session", diagnostic)
                    self.assertIn('not as a local one-shot command', diagnostic)
                    self.assertIn('Usage: ' + ' '.join(topic), diagnostic)

    def test_local_shell_requires_only_stdin_to_be_a_terminal(self):
        # This name is invalid on every host. LocalAccountProfile.Read cannot
        # reach any profile file or start a session even when stdin is a tty.
        args = ('local', '--profile', 'Not-a-profile')
        redirected = invoke(*args)
        self.assertEqual(redirected.returncode, 2, redirected)
        self.assertIn(b'Supply a local command or use a terminal', redirected.stderr)
        self.assertNotIn(b'Client operation failed', redirected.stderr)
        master, slave = pty.openpty()
        try:
            tty_input = subprocess.run(['dotnet', str(DLL), *args], stdin=slave,
                                       capture_output=True, timeout=5, check=False,
                                       env=dict(os.environ, HOME='/workspace', COLUMNS='72'))
        finally:
            os.close(slave)
            os.close(master)
        self.assertEqual(tty_input.returncode, 2, tty_input)
        self.assertIn(b'Client operation failed', tty_input.stderr)
        self.assertNotIn(b'Supply a local command or use a terminal', tty_input.stderr)

    def test_intent_follow_up_help_reuses_the_original_operation(self):
        root = ' '.join(self.check_help(invoke('--help')).split())
        steps = [root.index(f'confluxor help run {verb}')
                 for verb in ('intent', 'capture-source', 'execute-intent', 'review-intent')]
        self.assertEqual(steps, sorted(steps))
        self.assertIn('Keep the operation UUID from the submission receipt and reuse it', root)
        self.assertIn('required authority and funded capacity', root)
        for verb in ('capture-source', 'execute-intent', 'review-intent', 'export-intent', 'apply-intent'):
            with self.subTest(verb=verb):
                text = ' '.join(self.check_help(invoke('help', 'run', verb)).split())
                self.assertIn(f'run {verb} INTENT_OPERATION', text)
                self.assertIn('Reuse the operation UUID from the original run intent receipt.', text)
                self.assertIn('Do not generate a new UUID.', text)
                self.assertNotIn('generate a fresh one', text)
        submission = ' '.join(self.check_help(invoke('help', 'run', 'intent')).split())
        self.assertIn('generate a fresh one for a new action', submission)

    def test_lifecycle_help_distinguishes_new_ids_from_lookup_ids(self):
        def leaf(*topic):
            return ' '.join(self.check_help(invoke('help', *topic)).split())

        status = leaf('platform', 'qualification', 'status')
        self.assertIn('platform qualification status QUALIFICATION_OPERATION', status)
        self.assertIn('Reuse the operation UUID supplied to platform qualification start.', status)
        self.assertNotIn('generate a fresh one', status)
        self.assertIn('generate a fresh one for a new action', leaf('platform', 'qualification', 'start'))
        start = leaf('run', 'start')
        self.assertIn('run start TASK NEW_RUN MODE', start)
        self.assertIn('Caller-chosen UUID for the new run', start)
        self.assertNotIn('Run UUID from run history', start)
        self.assertIn('RUN — Run UUID from run history or the intent receipt.', leaf('run', 'show'))

    def test_leaf_help_documents_uuid_and_file_fields(self):
        cases = [
            (('task', 'show'), ('nonzero 8-4-4-4-12',)),
            (('questions', 'answer'), ('The CLI checks', 'scope.workspace', 'matching the selected workspace',
                                      'signed 64-bit JSON integer', 'values (a JSON object)',
                                      'The API also requires scope.task', 'scope.revision',
                                      'explicit answers for every required fact key',
                                      'The server checks the full scope, version and completeness.')),
            (('report', 'outcome'), ('operation and run are nonzero 8-4-4-4-12 UUID strings',
                                    'expectedRevision is a nonnegative signed 64-bit JSON integer',
                                    'candidateDigest and reportDigest', '64 hexadecimal digits (either case)',
                                    'as a string, or null', 'supersedes is a nonzero 8-4-4-4-12 UUID string or null',
                                    'materialRework is a JSON boolean, not null')),
        ]
        for topic, phrases in cases:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                for phrase in phrases:
                    self.assertIn(phrase, text)

    def test_workspace_admin_help_distinguishes_authority_from_workspace_selection(self):
        for topic in [('source', 'sync'), ('source', 'reconcile'),
                      ('workspace', 'allowance'), ('recovery', 'resolve')]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('Requires workspace administrator authority in the selected workspace.', text)
                self.assertIn('Selecting a workspace does not grant that authority.', text)

    def test_observation_help_distinguishes_admin_views_from_self_financial(self):
        for view in ('execution', 'financial', 'quality', 'providers', 'self-financial'):
            with self.subTest(view=view):
                text = ' '.join(self.check_help(invoke('help', 'observe', view)).split())
                self.assertIn('FROM_DAY — Inclusive start date in UTC, yyyy-MM-dd.', text)
                self.assertIn('UNTIL_DAY — Exclusive end date in UTC, yyyy-MM-dd; 1–31 days after FROM_DAY.', text)
                if view == 'self-financial':
                    self.assertIn('Active members can inspect their own charges in the selected workspace.', text)
                    self.assertNotIn('Requires workspace administrator authority in the selected workspace.', text)
                else:
                    self.assertIn('Requires workspace administrator authority in the selected workspace.', text)
                    self.assertIn('Selecting a workspace does not grant that authority.', text)

    def test_stop_policy_help_documents_both_disabled_provider_forms(self):
        for verb in ('plan', 'stage'):
            with self.subTest(verb=verb):
                text = ' '.join(self.check_help(invoke('help', 'platform', verb)).split())
                for phrase in ('up to 128 distinct entries, one per argument',
                               'Comma-joined length at most 4096.',
                               'a simple ID of 1–128 ASCII letters, digits, hyphens, underscores or dots.',
                               'Qualified provider reference format: [A-Za-z0-9][A-Za-z0-9._:/-]{0,127}.'):
                    self.assertIn(phrase, text)

    def test_exception_history_help_documents_cursor_format_and_bounds(self):
        text = ' '.join(self.check_help(invoke('help', 'observe', 'exception-history')).split())
        for phrase in ('Use nextAfter verbatim from the previous exception-history page.',
                       '1–80 characters total', 'four dot-separated parts: TICKS.KIND.REQUEST_UUID.ORDINAL.',
                       'TICKS and ORDINAL each contain at most 19 ASCII decimal digits.', 'KIND is 0 or 1.',
                       'REQUEST_UUID is a nonzero UUID written as 32 hexadecimal digits without hyphens.'):
            self.assertIn(phrase, text)

    def test_allocation_help_requires_distinct_accounts_only_for_transfer(self):
        for ledger in ('metered', 'prepaid'):
            for action in ('create', 'transfer'):
                with self.subTest(ledger=ledger, action=action):
                    text = ' '.join(self.check_help(invoke('help', 'platform', 'allocation', ledger, action)).split())
                    self.assertIn('TO_ACCOUNT — Destination account UUID from the allocation ledger.', text)
                    if action == 'transfer':
                        self.assertIn('TO_ACCOUNT must differ from FROM_ACCOUNT.', text)
                    else:
                        self.assertNotIn('FROM_ACCOUNT', text)
                        self.assertNotIn('must differ', text)

    def test_platform_help_documents_command_specific_authority(self):
        cases = [
            (('platform', 'queue'), ('current human installation grant', 'queue-read token scope')),
            (('platform', 'create-workspace'), ('current installation grant to create team workspaces',
                                                'From platform capabilities, use the revision for',
                                                'installation.workspaces.create as GRANT_SHA256')),
        ]
        for topic, phrases in cases:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                for phrase in phrases:
                    self.assertIn(phrase, text)
                self.assertIn('Neither this command nor its flags grant authority.', text)

    def test_launcher_prerequisites_precede_help_output(self):
        origin = ('--origin', 'https://127.0.0.1:1')
        loopback = ('local-login', 'https://127.0.0.1:8443')
        unscoped = (*origin, '--token-stdin')
        for args, diagnostic in [
            ((*unscoped, 'project', 'list'), b'--workspace'),
            ((*origin, 'workspace', 'list'), b'--token-stdin'),
            ((*origin, '--workspace', 'not-a-uuid', '--token-stdin', 'project', 'list'), b'workspace UUID'),
            (loopback, b'--loopback-ca'),
        ]:
            for vector in ((*args, '--help'), ('help', *args)):
                with self.subTest(vector=vector):
                    result = invoke(*vector)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertEqual(result.stdout, b'')
                    self.assertIn(diagnostic, result.stderr)
                    self.assertIn(b'Usage:', result.stderr)
        for args in [('help', 'local-login'), ('local-login', '--help'),
                     ('--loopback-ca', '/not-read.pem', *loopback, '--help'),
                     (*unscoped, 'workspace', 'list', '--help')]:
            self.check_help(invoke(*args))
        for prefix in [('local', '--profile', 'missing-profile'), MANAGED]:
            for launcher in ('login', 'local-login', 'issuer-check'):
                for vector in ((*prefix, launcher, '--help'), ('help', *prefix, launcher),
                               (*prefix, launcher, 'not-read.json', '-h')):
                    with self.subTest(vector=vector):
                        result = invoke(*vector)
                        self.assertEqual(result.returncode, 2, result)
                        self.assertEqual(result.stdout, b'')
                        self.assertIn(b'Unknown help topic', result.stderr)
                        self.assertIn(b'Usage:', result.stderr)

    def test_explicit_managed_help_does_not_treat_missing_token_flag_as_root_help(self):
        for prefix, marker in product((MANAGED[:2], MANAGED[:4]), ('--help', '-h', 'help')):
            with self.subTest(prefix=prefix, marker=marker):
                self.check_help(invoke(*prefix, marker))
                result = invoke('help', *prefix, marker)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertTrue(result.stderr.startswith(b'Managed commands require --token-stdin'), result)
                self.assertIn(b'Usage:', result.stderr)

    def test_explicit_help_rejects_commandless_one_shot_launchers(self):
        local = ('local', '--profile', 'missing-profile', '--owner', 'bootstrap')
        for args in [('local', '--json'), (*local, '--json')]:
            with self.subTest(local=args):
                result = invoke('help', *args)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertIn(b'Supply a local command after --json.', result.stderr)
                self.assertIn(b'Usage: confluxor local', result.stderr)
                ordinary = invoke(*args)
                self.assertEqual(ordinary.returncode, 2, ordinary)
                self.assertEqual(json.loads(ordinary.stdout), envelope('invalid-or-unavailable', 0))
        for scoped, json_flag in product((MANAGED[:2], MANAGED[:4]), ((), ('--json',))):
            args = (*scoped, '--token-stdin', *json_flag)
            with self.subTest(managed=args):
                result = invoke('help', *args)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertIn(b'Supply a command after --token-stdin', result.stderr)
                self.assertIn(b'Managed launcher: confluxor', result.stderr)
                ordinary = invoke(*args)
                self.assertEqual(ordinary.returncode, 2, ordinary)
                if json_flag:
                    self.assertEqual(json.loads(ordinary.stdout), envelope('invalid-or-unavailable', 0))
                else:
                    self.assertEqual(ordinary.stdout, b'')
                    self.assertEqual(ordinary.stderr.splitlines()[0].decode(), LEGACY_USAGE)
                self.check_help(invoke(*args, '--help'))
        self.check_help(invoke('help', 'local'))
        self.check_help(invoke('help', *local))
        self.check_help(invoke(*local, '--json', '--help'))

    def test_ordinary_managed_launcher_failures_keep_legacy_primary_output(self):
        origin = MANAGED[:2]
        command = ('task', 'show', UUID)
        cases = [
            (('--origin', 'not-a-uri', '--token-stdin'), command, b'Supply a valid HTTPS origin'),
            (origin, command, b'Managed commands require --token-stdin'),
            ((*origin, '--workspace', UUID), command, b'Managed commands require --token-stdin'),
            ((*origin, '--workspace', UUID, '--token-stdin'), (), b'Supply a command and redirect'),
            ((*origin, '--token-stdin'), command, b'This managed command needs --workspace UUID'),
        ]
        json_outputs = []
        for prefix, tail, guidance in cases:
            for flags in ((), ('--json',)):
                with self.subTest(prefix=prefix, tail=tail, flags=flags):
                    result = invoke(*prefix, *flags, *tail)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertIn(guidance, result.stderr)
                    self.assertIn(b'Usage:', result.stderr)
                    if tail:
                        self.assertIn(b'task show TASK', b' '.join(result.stderr.split()))
                    if flags and '--token-stdin' in prefix:
                        self.assertEqual(json.loads(result.stdout), envelope('invalid-or-unavailable', 0))
                        json_outputs.append(result.stdout)
                        self.assertNotIn(LEGACY_USAGE.encode(), result.stderr)
                    else:
                        self.assertEqual(result.stdout, b'')
                        self.assertEqual(result.stderr.splitlines()[0].decode(), LEGACY_USAGE)
        self.assertEqual(len(set(json_outputs)), 1)

    def test_early_launcher_failures_only_use_json_in_the_consumed_flag_slot(self):
        source = ('source', 'status', UUID, '--json')
        for prefix, guidance in [
            (('--origin', 'not-a-uri', '--token-stdin'), b'Supply a valid HTTPS origin'),
            (MANAGED[:2], b'Managed commands require --token-stdin'),
            (MANAGED[:4], b'Managed commands require --token-stdin'),
        ]:
            plain = invoke(*prefix, *source)
            flagged = invoke(*prefix, '--json', *source)
            with self.subTest(prefix=prefix):
                for result in (plain, flagged):
                    self.assertEqual(result.returncode, 2, result)
                    self.assertIn(guidance, result.stderr)
                    self.assertIn(b'source status CONNECTION CONTAINER', b' '.join(result.stderr.split()))
                self.assertEqual(plain.stdout, b'')
                self.assertEqual(plain.stderr.splitlines()[0].decode(), LEGACY_USAGE)
                if '--token-stdin' in prefix:
                    self.assertEqual(json.loads(flagged.stdout), envelope('invalid-or-unavailable', 0))
                else:
                    self.assertEqual((flagged.stdout, flagged.stderr), (plain.stdout, plain.stderr))
        for args in [('not-a-launcher', '--json'), ('login', 'unread.json', '--json'),
                     ('issuer-check', 'unread.json', '--issuer-ca', '--json', 'extra')]:
            with self.subTest(args=args):
                result = invoke(*args)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertEqual(result.stderr.splitlines()[0].decode(), LEGACY_USAGE)
                self.assertIn(b'Usage:', result.stderr)

    def test_terminal_input_failure_uses_only_the_managed_json_flag(self):
        master, slave = pty.openpty()
        try:
            for flags in ((), ('--json',)):
                with self.subTest(flags=flags):
                    result = subprocess.run(
                        ['dotnet', str(DLL), *MANAGED[:-1], *flags, 'source', 'status', UUID, '--json'],
                        stdin=slave, capture_output=True, timeout=5, check=False,
                        env=dict(os.environ, HOME='/workspace', COLUMNS='72'))
                    self.assertEqual(result.returncode, 2, result)
                    self.assertIn(b'Supply a command and redirect', result.stderr)
                    self.assertIn(b'source status CONNECTION CONTAINER', b' '.join(result.stderr.split()))
                    if flags:
                        self.assertEqual(json.loads(result.stdout), envelope('invalid-or-unavailable', 0))
                    else:
                        self.assertEqual(result.stdout, b'')
                        self.assertEqual(result.stderr.splitlines()[0].decode(), LEGACY_USAGE)
        finally:
            os.close(slave)
            os.close(master)

    def test_malformed_launcher_help_is_stderr_only_but_bound_markers_are_literal(self):
        cases = [
            (('local', '--json', '--owner', 'bogus'), b'Choose the local profile and command explicitly.'),
            (('local', '--json', '--profile', 'missing-profile'), b'Choose the local profile and command explicitly.'),
            ((*MANAGED[:2], '--json'), b'Managed commands require --token-stdin'),
            ((*MANAGED[:4], '--json'), b'Managed commands require --token-stdin'),
            ((*MANAGED[:2], '--token-stdin', '--workspace', UUID), b'Place managed launcher flags'),
        ]
        for prefix, guidance in cases:
            topic = ('task', 'show')
            for args in [('help', *prefix, *topic), *[(*prefix, *topic, marker) for marker in ('--help', '-h', 'help')]]:
                with self.subTest(args=args):
                    result = invoke(*args)
                    self.assertEqual((result.returncode, result.stdout), (2, b''))
                    self.assertTrue(result.stderr.startswith(guidance), result)
                    self.assertIn(b'Usage: confluxor local [--profile NAME] [--json] task show TASK',
                                  b' '.join(result.stderr.split()))
            command = ('source', 'status', UUID)
            baseline = invoke(*prefix, *command, 'ordinary-container')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertIn(b'Usage:', baseline.stderr)
            for marker in ('--help', '-h', 'help'):
                with self.subTest(prefix=prefix, literal=marker):
                    observed = invoke(*prefix, *command, marker)
                    self.assertEqual((observed.returncode, observed.stdout, observed.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        for prefix in [('local', '--json', '--owner'), ('local', '--json', '--profile'),
                       (*MANAGED[:2], '--token-stdin', '--json', '--workspace')]:
            baseline = invoke(*prefix, 'ordinary-value', 'task', 'show')
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertTrue(baseline.stdout, baseline)
            for marker in ('--help', '-h', 'help'):
                with self.subTest(prefix=prefix, value=marker):
                    observed = invoke(*prefix, marker, 'task', 'show')
                    self.assertEqual((observed.returncode, observed.stdout, observed.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_ordinary_misplaced_launcher_flags_keep_leaf_guidance(self):
        task = ('task', 'show', UUID)
        usage = b'Usage: confluxor local [--profile NAME] [--json] task show TASK'
        primary = 'Choose the local profile and command explicitly.'
        for flags in ((), ('--json',)):
            local = ('local', *flags, '--owner', 'bogus', *task)
            managed = (*MANAGED[:2], '--token-stdin', *flags, '--workspace', UUID, *task)
            for args in (local, managed):
                with self.subTest(args=args):
                    result = invoke(*args)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertIn(usage, b' '.join(result.stderr.split()))
                    if args == local and flags:
                        self.assertEqual(json.loads(result.stdout), envelope('invalid-or-unavailable', 0))
                    elif args == local:
                        self.assertEqual(result.stdout, b'')
                        self.assertEqual(result.stderr.splitlines()[0].decode(), primary)
                    elif flags:
                        self.assertEqual(json.loads(result.stdout), envelope('invalid-command', 400))
                    else:
                        self.assertEqual(result.stdout, b'STATUS\tinvalid-command\nHTTP\t400\n')

    def test_duplicate_local_json_preserves_command_preflight_order(self):
        prefix = ('local', '--profile', 'Not-a-profile', '--json', '--json')
        command = ('task', 'list')
        for suffix, status in [
            ((), 'invalid-command'),
            (('--limit', '0'), 'invalid-pagination'),
            (('--limit', '0', '--poll', '1'), 'invalid-pagination'),
            (('--limit', '1'), 'invalid-pagination'),
        ]:
            with self.subTest(suffix=suffix):
                result = invoke(*prefix, *command, *suffix)
                self.assertEqual(result.returncode, 2, result)
                self.assertEqual(json.loads(result.stdout), envelope(status, 400))
                self.assertIn(b'Usage: confluxor local [--profile NAME] [--json] task list',
                              b' '.join(result.stderr.split()))
                self.assertNotIn(b'Client operation failed', result.stderr)
        for args in [('help', *prefix, *command), (*prefix, *command, '--help')]:
            with self.subTest(args=args):
                result = invoke(*args)
                self.assertEqual((result.returncode, result.stdout), (2, b''))
                self.assertTrue(result.stderr.startswith(b'Choose the local profile and command explicitly.'))
                self.assertIn(b'Usage: confluxor local [--profile NAME] [--json] task list',
                              b' '.join(result.stderr.split()))

    def test_invalid_local_login_keeps_legacy_primary_output_after_terminal_check(self):
        address = 'https://127.0.0.1:8443'
        cases = [
            ('local-login', address),
            ('--loopback-ca', '/not-read.pem', 'local-login', 'not-a-uri'),
            ('--loopback-ca', '/not-read.pem', 'local-login', address, '--owner', 'bogus'),
        ]
        for args in cases:
            with self.subTest(args=args):
                redirected = invoke(*args)
                self.assertEqual((redirected.returncode, redirected.stdout), (2, b''))
                self.assertEqual(redirected.stderr.splitlines()[0], b'Interactive login requires a terminal.')
                code, _, output = self.run_with_terminal_width(args, 72)
                self.assertEqual(code, 2, output)
                self.assertEqual(output.decode().splitlines()[0], LEGACY_USAGE)
                self.assertIn(b'Use --loopback-ca with the approved CA and HTTPS loopback origin.', output)
                self.assertIn(b'Usage: confluxor --loopback-ca PEM local-login', b' '.join(output.split()))

    def test_invalid_managed_origin_help_is_stderr_only_unless_marker_is_an_operand(self):
        prefix = ('--origin', 'not-a-uri', *MANAGED[2:])
        for command in [('task', 'show'), ('task', 'show', UUID), ('source', 'status', UUID, 'backlog')]:
            target = (*prefix, *command)
            for args in [('help', *target), *[(*target, marker) for marker in ('help', '--help', '-h')]]:
                with self.subTest(args=args):
                    result = invoke(*args)
                    self.assertEqual((result.returncode, result.stdout), (2, b''))
                    self.assertEqual(result.stderr.splitlines()[0], b'Supply a valid HTTPS origin without an application path.')
                    self.assertIn(b'Usage:', result.stderr)
        source = (*prefix, 'source', 'status', UUID)
        baseline = invoke(*source, 'backlog')
        self.assertEqual(baseline.returncode, 2, baseline)
        self.assertEqual(json.loads(baseline.stdout), envelope('invalid-or-unavailable', 0))
        for marker in ('help', '--help', '-h'):
            with self.subTest(literal=marker):
                result = invoke(*source, marker)
                self.assertEqual((result.returncode, result.stdout, result.stderr),
                                 (baseline.returncode, baseline.stdout, baseline.stderr))

    def test_management_ca_is_distinct_from_issuer_ca(self):
        for topic in [(), ('workspace', 'list'), ('task', 'show'), ('login',), ('local-login',)]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('CA for the private HTTPS loopback management endpoint, not the issuer CA.', text)
                self.assertIn('Place it before --origin', text)
        login = ' '.join(self.check_help(invoke('help', 'login')).split())
        self.assertIn('--issuer-ca PEM supplies the approved trust anchor for issuer discovery and sign-in', login)
        issuer = ' '.join(self.check_help(invoke('help', 'issuer-check')).split())
        self.assertNotIn('--loopback-ca', issuer)
        result = invoke('help', '--loopback-ca', '/not-read.pem', '--origin', 'https://example.invalid',
                        '--token-stdin', 'workspace', 'list')
        self.assertEqual((result.returncode, result.stdout), (2, b''))
        self.assertIn(b'private HTTPS loopback management origin', result.stderr)
        self.assertIn(b'Usage:', result.stderr)

    def test_managed_export_help_requires_private_loopback_for_complete_invocations(self):
        topic = ('run', 'export-intent')
        args = (*topic, UUID, '--poll', '1')
        ca = ('--loopback-ca', '/not-read-export-ca.pem')
        remote = ('--origin', 'https://example.invalid', *MANAGED[2:])
        self.check_help(invoke('help', *topic))
        for prefix in (MANAGED, remote, (*ca, *remote)):
            self.check_help(invoke(*prefix, *topic, '--help'))
            for vector in ((*prefix, *args, '--help'), ('help', *prefix, *args)):
                with self.subTest(vector=vector):
                    result = invoke(*vector)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertEqual(result.stdout, b'')
                    self.assertIn(b'private HTTPS loopback origin and --loopback-ca PEM',
                                  b' '.join(result.stderr.split()))
                    self.assertIn(b'Usage:', result.stderr)
        self.check_help(invoke(*ca, *MANAGED, *args, '--help'))
        self.check_help(invoke('help', *ca, *MANAGED, *args))

    def test_complete_help_checks_management_ca_path_and_host_without_io(self):
        login = ('login', 'unread-registration.json')
        address = 'https://127.0.0.1:8443'
        local_login = ('local-login', address)
        unscoped = (*MANAGED[:2], *MANAGED[4:])
        managed_read = (*unscoped, 'workspace', 'list')
        managed_export = (*MANAGED, 'run', 'export-intent', UUID)

        def reject(target, guidance):
            for vector in (('help', *target), (*target, '--help'), (*target, '-h')):
                with self.subTest(vector=vector):
                    result = invoke(*vector, cwd=directory)
                    self.assertEqual((result.returncode, result.stdout), (2, b''))
                    self.assertIn(guidance, b' '.join(result.stderr.split()))
                    self.assertIn(b'Usage:', result.stderr)

        with tempfile.TemporaryDirectory(prefix='confluxor-help-management-ca-') as directory:
            absolute = Path(directory).resolve() / 'missing-management-ca.pem'
            ca = ('--loopback-ca', str(absolute))
            self.assertFalse(absolute.exists())
            for target in (login, local_login, managed_read, managed_export):
                reject(('--loopback-ca', 'relative.pem', *target), b'Supply an absolute PEM path after --loopback-ca.')
                self.check_help(invoke('help', *ca, *target, cwd=directory))
                self.check_help(invoke(*ca, *target, '--help', cwd=directory))
            for host in ('localhost', '[::1]', '127.0.0.2'):
                origin = f'https://{host}:8443'
                reject((*ca, 'local-login', origin), b'Unknown help topic or invalid arguments')
                reject((*ca, '--origin', origin, *managed_read[2:]), b'loopback management origin on 127.0.0.1')
                reject((*ca, '--origin', origin, *managed_export[2:]), b'Managed export requires a private HTTPS loopback origin')
                self.check_help(invoke(*ca, '--origin', origin, *MANAGED[2:], 'run', 'export-intent', '--help', cwd=directory))
            for topic in (('login',), ('local-login',), (*unscoped, 'task', 'show'),
                          (*MANAGED, 'run', 'export-intent')):
                self.check_help(invoke('help', '--loopback-ca', 'relative.pem', *topic, cwd=directory))
            text = self.check_help(invoke('help', 'local-login', cwd=directory))
            example, = shell_examples(text, 72)
            self.assertEqual(example[:4], ['confluxor', '--loopback-ca', '/absolute/path/to/management-ca.pem', 'local-login'])

    def test_empty_managed_credential_shows_stdin_and_command_guidance(self):
        command = ('task', 'show', UUID)
        for prefix in (MANAGED, MANAGED[:-1]):
            with self.subTest(prefix=prefix):
                result = invoke(*prefix, *command)
                self.assertEqual(result.returncode, 2, result)
                self.assertIn(b'Credential input unavailable.', result.stdout + result.stderr)
                syntax = b'Managed syntax: confluxor --origin HTTPS_ORIGIN [--workspace UUID] --token-stdin [--json] COMMAND'
                self.assertIn(syntax, result.stderr)
                self.assertIn(b'authorized credential on redirected stdin', result.stderr)
                self.assertIn(b'Usage:', result.stderr)
                self.assertIn(b'task show TASK', b' '.join(result.stderr.split()))
                self.assertNotIn(b'Managed syntax:', result.stdout)
                self.assertNotIn(b'Usage:', result.stdout)
        # A malformed scope still fails before credential ingestion.
        denied = invoke(*MANAGED[:3], 'not-a-workspace', *MANAGED[4:], *command)
        self.assertEqual(denied.returncode, 5, denied)
        self.assertEqual(json.loads(denied.stdout), envelope('workspace-denied', 0))
        self.assertNotIn(b'Credential input unavailable.', denied.stdout + denied.stderr)

    def test_managed_workspace_denials_offer_distinct_recovery(self):
        command = ('task', 'show', UUID)
        primary = 'Workspace selection denied; no command was sent.'
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-managed-workspace-') as directory:
            probe = build_probe(Path(directory))
            for json_mode in (True, False):
                with self.subTest(json_mode=json_mode):
                    malformed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:-1])
                    if json_mode:
                        malformed += ('--json',)
                    result = invoke(*malformed, *command)
                    self.assertEqual(result.returncode, 5, result)
                    diagnostic = result.stderr.decode()
                    self.assertIn('Correct --workspace: supply a nonzero workspace UUID', diagnostic)
                    self.assertIn('workspace list in an authorized session', diagnostic)
                    self.assertIn('Usage:', diagnostic)
                    self.assertNotIn('Credential input unavailable', diagnostic)

                    # Model a denied membership request without TLS, a service,
                    # or a real credential. Use the same selector as the launcher.
                    denied = probe(managedWorkspaceDenied=True, jsonMode=json_mode)
                    self.assertEqual(denied['exit'], 5)
                    denial = denied['diagnostic']
                    self.assertIn('Run workspace list in an authorized session', denial)
                    self.assertIn('contact your deployment administrator', denial)
                    self.assertIn('Usage:', denial)
                    self.assertNotIn('Correct --workspace', denial)
                    request, = denied['requests']
                    self.assertEqual((request['method'], request['target']),
                                     ('GET', f'/api/v1/workspaces/{UUID}/membership'))
                    if json_mode:
                        expected = envelope('workspace-denied', 0)
                        self.assertEqual(json.loads(result.stdout), expected)
                        self.assertEqual(json.loads(denied['stdout']), expected)
                        self.assertNotIn(primary, diagnostic + denial)
                    else:
                        self.assertEqual((result.stdout, denied['stdout']), (b'', ''))
                        self.assertEqual(diagnostic.splitlines()[0], primary)
                        self.assertEqual(denial.splitlines()[0], primary)

    def test_local_default_workspace_denial_shows_recovery_guidance(self):
        # Exercise the post-sign-in selection with an in-memory handler. No
        # prepared profile, account proof, Worker, or real credential is needed.
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-local-default-') as directory:
            observed = build_probe(Path(directory))(localDefaultDenied=True)
        self.assertEqual(observed['exit'], 2)
        self.assertEqual(observed['failureMessage'], 'The personal workspace is no longer authorized.')
        guidance = ' '.join(observed['guidance'].split())
        self.assertIn('workspace list in an authorized managed session', guidance)
        self.assertIn('Contact your deployment administrator', guidance)
        self.assertIn('Usage: confluxor local [--profile NAME] [--json] task show TASK', guidance)
        request, = observed['requests']
        self.assertEqual((request['method'], request['target']),
                         ('GET', f'/api/v1/workspaces/{UUID}/membership'))

    def test_missing_local_default_workspace_preserves_client_results(self):
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-local-onboarding-') as directory:
            probe = build_probe(Path(directory))
            for page in ({}, {'defaultPersonalWorkspace': None}):
                with self.subTest(page=page):
                    scoped = probe(localWorkspacePage=page, localCommand=['task', 'show', UUID])
                    self.assertEqual(scoped['exit'], 2)
                    self.assertEqual(scoped['result'], envelope('workspace-required', 400))
                    self.assertIsNone(scoped['failureMessage'])
                    self.assertEqual(scoped['requests'], [])
                    guidance = ' '.join(scoped['guidance'].split())
                    self.assertIn('No default personal workspace is available', guidance)
                    self.assertIn('Run bootstrap status with the same local profile', guidance)
                    self.assertIn('approved onboarding procedure (#42)', guidance)
                    self.assertIn('Usage: confluxor local [--profile NAME] [--json] task show TASK', guidance)
                    self.assertEqual(scoped['guidance'].count('No default personal workspace is available'), 1)
                    self.assertEqual(scoped['guidance'].count('Usage:'), 1)
                    self.assertNotIn('verify the task ID', guidance)

                    unscoped = probe(localWorkspacePage=page, localCommand=['workspace', 'list', '--limit', '1', '--poll', '1'])
                    self.assertEqual(unscoped['exit'], 2)
                    self.assertEqual(unscoped['result'], envelope('not-found-or-denied', 404))
                    self.assertNotIn('No default personal workspace', unscoped['guidance'])
                    self.assertIn('Usage: confluxor local', unscoped['guidance'])
                    request, = unscoped['requests']
                    self.assertEqual((request['method'], request['target']),
                                     ('GET', '/api/v1/session/workspaces?limit=1'))

                    signed_out = probe(localWorkspacePage=page, localCommand=['logout'])
                    self.assertEqual(signed_out['exit'], 0)
                    self.assertEqual(signed_out['result'], envelope('signed-out', 0))
                    self.assertEqual(signed_out['guidance'], '')
                    self.assertEqual(signed_out['requests'], [])

    def test_one_shot_not_found_keeps_the_client_result_and_offers_recovery(self):
        command = ('task', 'show', UUID)
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-not-found-') as directory:
            probe = build_probe(Path(directory))
            for local in (False, True):
                with self.subTest(local=local):
                    observed, = probe(topics=[], vectors=[command], localExecution=local)['vectors']
                    self.check_request(command, observed)
                    self.assertNotIn('Usage:', observed['stdout'])
                    self.assertNotIn('Use task list', observed['stdout'])
                    diagnostic = ' '.join(observed['executionError'].split())
                    self.assertIn('Use task list in the intended authorized workspace to verify the task ID.', diagnostic)
                    self.assertIn('Usage: confluxor local [--profile NAME] [--json] task show TASK', diagnostic)

    def test_managed_export_denial_preserves_the_client_result(self):
        command = ('run', 'export-intent', UUID, '--poll', '1')
        # A real invocation still reports earlier launcher failures first.
        closed = invoke(*MANAGED, *command)
        self.assertEqual(closed.returncode, 2, closed)
        self.assertEqual(json.loads(closed.stdout), envelope('invalid-or-unavailable', 0))
        malformed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
        denied = invoke(*malformed, *command)
        self.assertEqual(denied.returncode, 5, denied)
        self.assertEqual(json.loads(denied.stdout), envelope('workspace-denied', 0))
        for result, first, recovery in (
            (closed, b'Credential input unavailable.', b'an authorized credential on redirected stdin'),
            (denied, b'Correct --workspace: supply a nonzero workspace UUID', b'workspace list in an authorized session'),
        ):
            with self.subTest(result=result.args):
                diagnostic, usage, leaf = result.stderr.partition(b'\nUsage:')
                self.assertTrue(usage, result.stderr)
                self.assertTrue(diagnostic.startswith(first), diagnostic)
                self.assertIn(recovery, b' '.join(diagnostic.split()))
                self.assertNotIn(b'Managed export requires', diagnostic)
                self.assertIn(b'Managed export requires', leaf)

        # Exercise the ordinary one-shot executor after mock membership selection
        # using the existing in-memory handler, not a service or real credential.
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-export-') as directory:
            probe = build_probe(Path(directory))
            for origin, private in [('https://127.0.0.1:1/', False), ('https://example.invalid/', True)]:
                with self.subTest(origin=origin, private=private):
                    observed, = probe(topics=[], vectors=[command], origin=origin, privateLoopback=private)['vectors']
                    self.assertEqual(observed['exit'], 2)
                    self.assertEqual(observed['result'], envelope('local-export-required', 403))
                    self.assertEqual(observed['requests'], [])
                    diagnostic = ' '.join(observed['executionError'].split())
                    self.assertIn('private HTTPS loopback origin and --loopback-ca PEM before --origin', diagnostic)
                    self.assertIn('run export-intent', diagnostic)

    def test_disabled_provider_operands_are_not_options(self):
        managed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
        for args in (*STOP_LITERAL, *STOP_POLL_LITERAL):
            with self.subTest(args=args):
                result = invoke(*managed, *args)
                self.assertEqual(result.returncode, 5, result)
                self.assertEqual(json.loads(result.stdout), envelope('workspace-denied', 0))
                self.check_help(invoke('help', *MANAGED, *args))

    def test_duplicate_help_shaped_provider_ids_are_encoder_errors(self):
        for args in STOP_DUPLICATES:
            with self.subTest(args=args):
                # A malformed workspace would win if the command got past preflight.
                managed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
                result = invoke(*managed, *args)
                self.assertEqual(result.returncode, 2, result)
                self.assertEqual(json.loads(result.stdout), envelope('unavailable-or-invalid-input', 503))
                self.assertIn(b'Usage:', result.stderr)
                self.assertNotIn(b'Unknown help topic', result.stderr)
                literal = invoke(*managed, *args[:-1])
                self.assertEqual(literal.returncode, 5, literal)
                self.assertEqual(json.loads(literal.stdout), envelope('workspace-denied', 0))
                self.check_help(invoke('help', *MANAGED, *args[:-1]))
                explicit = invoke('help', *MANAGED, *args)
                self.assertEqual(explicit.returncode, 2, explicit)
                self.assertEqual(explicit.stdout, b'')
                self.assertIn(b'Unknown help topic', explicit.stderr)

    def test_model_reference_values_are_not_help_markers(self):
        topic = ('workspace', 'restrict-routing')
        command = (*topic, UUID, '0', SHA, '0', '-', '-')
        model = 'b' * 64
        for before, after in [((), ()), ((), (model,)), ((model,), ()),
                              ((), (model, '--poll', '1'))]:
            baseline = invoke(*MANAGED, *command, *before, 'not-a-model-digest', *after)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
            self.assertIn(b'Usage:', baseline.stderr)
            self.assertNotIn(b'Unknown help topic', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(before=before, after=after, marker=marker):
                    literal = invoke(*MANAGED, *command, *before, marker, *after)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        self.check_help(invoke(*MANAGED, *topic, '--help'))
        self.check_help(invoke('help', *MANAGED, *command, model))

    def test_provider_limit_values_are_not_help_markers(self):
        topic = ('workspace', 'provider-input-limits')
        command = (*topic, UUID, '0', SHA, 'demo')
        for field, before, after in [('WORDS', ('demo',), ('65536',)),
                                     ('BYTES', ('demo', '1'), ())]:
            baseline = invoke(*MANAGED, *command, *before, 'bogus', *after)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
            self.assertIn(b'Usage:', baseline.stderr)
            self.assertNotIn(b'Unknown help topic', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(field=field, marker=marker):
                    literal = invoke(*MANAGED, *command, *before, marker, *after)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        self.check_help(invoke(*MANAGED, *topic, '--help'))
        self.check_help(invoke('help', *MANAGED, *command, 'demo', '1', '65536'))

    def test_installation_input_limit_values_are_not_help_markers(self):
        topic = ('platform', 'provider-config', 'input-limits', 'set')
        prefix = (*MANAGED, *topic, UUID, '0', 'demo')
        for field, before, after in [('WORDS', (), ('65536',)), ('BYTES', ('1',), ())]:
            baseline = invoke(*prefix, *before, 'bogus', *after)
            self.assertEqual(baseline.returncode, 2, baseline)
            self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
            self.assertIn(b'Usage:', baseline.stderr)
            self.assertNotIn(b'Unknown help topic', baseline.stderr)
            for marker in ('help', '--help', '-h'):
                with self.subTest(field=field, marker=marker):
                    literal = invoke(*prefix, *before, marker, *after)
                    self.assertEqual((literal.returncode, literal.stdout, literal.stderr),
                                     (baseline.returncode, baseline.stdout, baseline.stderr))
        topic_help = self.check_help(invoke(*MANAGED, *topic, '--help'))
        self.assertEqual(topic_help, self.check_help(invoke(*prefix, '1', '65536', '--help')))

    def test_provider_list_guidance_is_specific_to_variadic_operands(self):
        for topic, phrases in [
            (('workspace', 'restrict-providers'), ('0–64 distinct provider references, one per argument',)),
            (('workspace', 'provider-input-limits'), ('0–64 PROVIDER WORDS BYTES triples',
                                                     'Each provider may appear at most once',
                                                     'Each word and byte limit is 1–786432')),
        ]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                for phrase in phrases:
                    self.assertIn(phrase, text)
        fixed = ' '.join(self.check_help(invoke('help', 'platform', 'provider-config', 'input-limits', 'set')).split())
        self.assertIn('PROVIDER WORDS BYTES', fixed)
        self.assertNotIn('0–64', fixed)
        self.assertNotIn('Each provider may appear at most once', fixed)

    def test_duplicate_help_provider_references_are_encoder_errors(self):
        command = ('workspace', 'restrict-providers', UUID, '0', SHA)
        managed = (*MANAGED[:3], 'not-a-workspace', *MANAGED[4:])
        baseline = invoke(*managed, *command, 'demo', 'demo')
        self.assertEqual(baseline.returncode, 2, baseline)
        self.assertEqual(json.loads(baseline.stdout), envelope('unavailable-or-invalid-input', 503))
        self.assertIn(b'Usage:', baseline.stderr)
        duplicate = invoke(*managed, *command, 'help', 'help')
        self.assertEqual((duplicate.returncode, duplicate.stdout, duplicate.stderr),
                         (baseline.returncode, baseline.stdout, baseline.stderr))
        explicit = invoke('help', *MANAGED, *command, 'help', 'help')
        self.assertEqual(explicit.returncode, 2, explicit)
        self.assertEqual(explicit.stdout, b'')
        self.assertIn(b'Unknown help topic', explicit.stderr)
        self.assertIn(b'Usage:', explicit.stderr)
        self.check_help(invoke('help', *MANAGED, *command, 'help'))
        single = invoke(*managed, *command, 'help')
        self.assertEqual(single.returncode, 5, single)
        self.assertEqual(json.loads(single.stdout), envelope('workspace-denied', 0))

    def test_provider_reference_format_is_shared_across_operand_forms(self):
        topics = [('platform', 'provider-config', 'input-limits', 'set'),
                  ('workspace', 'restrict-providers'), ('workspace', 'restrict-routing'),
                  ('workspace', 'provider-input-limits')]
        for topic in topics:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('Qualified provider reference format: [A-Za-z0-9][A-Za-z0-9._:/-]{0,127}.', text)
        self.assertIn('PROVIDERS_CSV is the effective provider list from workspace providers.', text)
        self.assertIn('Each PROVIDER in a limit triple must appear in that list and use the same reference format.', text)

    def test_leaf_launcher_and_poll_guidance(self):
        def leaf(*topic):
            return ' '.join(self.check_help(invoke('help', *topic)).split())

        cancel = leaf('run', 'cancel')
        self.assertIn('Managed usage: confluxor [--loopback-ca PEM] --origin HTTPS_ORIGIN --workspace UUID --token-stdin [--json] run cancel TASK RUN [--poll 1]', cancel)
        self.assertIn('Counts 2–20 are rejected for writes', cancel)
        self.assertIn('Managed usage: confluxor [--loopback-ca PEM] --origin HTTPS_ORIGIN [--workspace UUID] --token-stdin [--json] workspace list', leaf('workspace', 'list'))
        export = leaf('run', 'export-intent')
        self.assertIn('Managed usage: confluxor --loopback-ca PEM --origin LOOPBACK_HTTPS_ORIGIN --workspace UUID', export)
        self.assertIn('A remote managed origin cannot export', export)
    def test_interactive_confirmation_help(self):
        for topic in [('candidate', 'approve'), ('run', 'apply-intent'), ('report', 'outcome')]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('inside a terminal session', text)
                self.assertNotIn('Managed usage:', text)

    def test_full_interactive_help_rejects_write_poll_counts_but_one_shot_keeps_gate(self):
        cases = [
            (('candidate', 'approve', UUID, OTHER), 'interactive-approval-required'),
            (('run', 'apply-intent', UUID, SHA.upper()), 'interactive-approval-required'),
            (('report', 'outcome', UUID, 'not-read.json'), 'interactive-outcome-confirmation-required'),
        ]
        local = ('local', '--profile', 'missing-profile', '--json')
        for command, status in cases:
            topic = command[:2]
            with self.subTest(topic=topic):
                text = self.check_help(invoke('help', *topic))
                self.assertIn('[--poll 1]', ' '.join(text.split()))
                self.check_help(invoke('help', *command, '--poll', '1'))
            for prefix in ((), MANAGED, local):
                for count in ('2', '20'):
                    target = (*prefix, *command, '--poll', count)
                    for args in (('help', *target), (*target, '--help'), (*target, '-h')):
                        with self.subTest(args=args):
                            result = invoke(*args)
                            self.assertEqual(result.returncode, 2, result)
                            self.assertEqual(result.stdout, b'')
                            self.assertIn(b'Unknown help topic or invalid arguments', result.stderr)
                            self.assertIn(b'Usage: ' + ' '.join(topic).encode(), result.stderr)
                    if prefix:
                        with self.subTest(target=target):
                            ordinary = invoke(*target)
                            self.assertEqual(ordinary.returncode, 5, ordinary)
                            self.assertEqual(json.loads(ordinary.stdout), envelope(status, 403))
                            self.assertIn(b'Usage:', ordinary.stderr)

    def test_numeric_operand_help_explains_range_and_spelling(self):
        for topic, field, bounds in [
            (('platform', 'stage'), 'VERSION', '0–9223372036854775807'),
            (('platform', 'activate'), 'LIFECYCLE_SOURCE', '0–9223372036854775807'),
            (('observe', 'ack'), 'REVISION', '0–9223372036854775807'),
            (('recovery', 'resolve'), 'SOURCE_VERSION', '1–9223372036854775807'),
            (('platform', 'ceiling'), 'ACCOUNT_VERSION', '0–9223372036854775806'),
            (('project', 'set-member'), 'PROJECT_REVISION', '0–9223372036854775806'),
            (('run', 'intent'), 'PROFILE_REVISION', '1–9223372036854775806'),
            (('observe', 'policy'), 'AFTER_POLICY_VERSION', '0–1024'),
        ]:
            with self.subTest(topic=topic, field=field):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertRegex(text, rf'{field} — [^.]*\({bounds}; ASCII decimal digits only\)')

    def test_financial_help_explains_decimal_spelling(self):
        for topic in [('platform', 'ceiling'), ('platform', 'allocation', 'metered', 'create'),
                      ('workspace', 'allowance')]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('six fractional digits', text)
                self.assertIn('Use ASCII digits, with no sign or leading zeroes.', text)
                self.assertIn('Use 0 for a zero integer part (for example, 0.5).', text)
                self.assertIn('If you include a decimal point, put digits on both sides.', text)

    def test_scoped_session_command_help(self):
        for topic, operands, syntax, lifetime in [
            (('workspace',), (OTHER,), 'workspace WORKSPACE', 'A one-shot workspace selection does not persist to later invocations'),
            (('logout',), (), 'logout', "One-shot logout only clears that process's session"),
        ]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke(*MANAGED, *topic, *operands, '--help')).split())
                self.assertIn('Managed usage: confluxor [--loopback-ca PEM] --origin HTTPS_ORIGIN --workspace UUID --token-stdin [--json] ' + syntax, text)
                self.assertIn(lifetime, text)
                self.assertIn('later invocations', text)
                self.assertIn('whether launched locally or in managed mode', text)
                self.assertNotIn('not as a managed one-shot command', text)
                local = ' '.join(self.check_help(invoke('local', '--profile', 'confluxor-production',
                                                        *topic, *operands, '--help')).split())
                self.assertIn('Usage: ' + syntax, local)
                self.assertIn('Local usage: confluxor local [--profile NAME] [--json] ' + syntax, local)
                self.assertIn(lifetime, local)
                self.assertIn('later invocations', local)

    def test_pagination_leaf_guidance(self):
        for topic, phrases in [
            (('workspace', 'list'), ('--after UUID: use the nonzero 8-4-4-4-12 UUID cursor from the previous page',
                                     '--limit N: integer page size, 1–100')),
            (('run', 'history'), ('--after-version VERSION: use the event-version cursor from the previous page',
                                  'nonnegative signed 64-bit integer (0–9223372036854775807; decimal digits only)')),
            (('platform', 'governance'), ('--before POSITIVE_CURSOR: use the retained decision cursor from the previous page',
                                           'positive signed 64-bit integer (1–9223372036854775807; decimal digits only)')),
            (('observe', 'run-governance'), ('--limit N: integer page size, 1–25',)),
        ]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                for phrase in phrases:
                    self.assertIn(phrase, text)
                self.assertIn('Place pagination after operands and before --poll', text)

    def test_bootstrap_owner_help_rejects_complete_workspace_scoped_targets(self):
        ordinary = ('local', '--profile', 'missing-profile')
        owner = (*ordinary, '--owner', 'bootstrap', '--json')
        for command in [('task', 'show', UUID), ('project', 'list', '--limit', '1', '--poll', '1')]:
            for vector in [('help', *owner, *command), (*owner, *command, '--help'),
                           (*owner, *command, '-h')]:
                with self.subTest(vector=vector):
                    result = invoke(*vector)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertEqual(result.stdout, b'')
                    diagnostic = b' '.join(result.stderr.split())
                    self.assertIn(b'Local --owner bootstrap does not select a default workspace.', diagnostic)
                    self.assertIn(b'Omit --owner bootstrap to use an ordinary local session.', diagnostic)
                    self.assertIn(b'Usage:', diagnostic)
                    self.assertIn(' '.join(command[:2]).encode(), diagnostic)
            self.check_help(invoke('help', *ordinary, *command))
        for target in [('task', 'show'), ('bootstrap', 'status'),
                       ('workspace', 'list', '--limit', '1'), ('workspace', UUID), ('logout',)]:
            with self.subTest(target=target):
                self.check_help(invoke('help', *owner, *target))
                self.check_help(invoke(*owner, *target, '--help'))

    def test_bootstrap_owner_one_shot_preserves_workspace_gate_and_explains_recovery(self):
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-owner-workspace-') as directory:
            probe = build_probe(Path(directory))
            observed = probe(localBootstrapOwner=True, localCommand=['task', 'show', UUID])
            self.assertEqual(observed['exit'], 2)
            self.assertEqual(observed['result'], envelope('workspace-required', 400))
            self.assertEqual(observed['requests'], [])
            self.assertIsNone(observed['failureMessage'])
            guidance = ' '.join(observed['guidance'].split())
            self.assertIn('Local --owner bootstrap does not select a default workspace.', guidance)
            self.assertIn('Omit --owner bootstrap to use an ordinary local session.', guidance)
            self.assertIn('Usage: confluxor local [--profile NAME] [--json] task show TASK', guidance)
            self.assertNotIn('verify the task ID', guidance)

            unscoped = probe(localBootstrapOwner=True, localCommand=['workspace', 'list', '--limit', '1'])
            self.assertEqual(unscoped['result'], envelope('not-found-or-denied', 404))
            request, = unscoped['requests']
            self.assertEqual((request['method'], request['target']), ('GET', '/api/v1/session/workspaces?limit=1'))
            self.assertNotIn('Omit --owner bootstrap', unscoped['guidance'])

    def test_complete_local_personal_workspace_help_requires_owner_mode(self):
        topic = ('bootstrap', 'personal-workspace')
        command = (*topic, UUID, OTHER, 'Example')
        profile = ('local', '--profile', 'missing-profile')
        for options in ((), ('--json',)):
            local = (*profile, *options)
            owner = (*profile, '--owner', 'bootstrap', *options)
            for prefix in (local, owner):
                self.check_help(invoke('help', *prefix, *topic))
                self.check_help(invoke(*prefix, *topic, '--help'))
            for marker in ('--help', '-h', 'help'):
                def lookup(prefix):
                    return ('help', *prefix, *command) if marker == 'help' else (*prefix, *command, marker)

                with self.subTest(options=options, marker=marker):
                    result = invoke(*lookup(local))
                    self.assertEqual((result.returncode, result.stdout), (2, b''))
                    diagnostic = b' '.join(result.stderr.split())
                    self.assertIn(b'requires --owner bootstrap before the command', diagnostic)
                    self.assertIn(b'approved onboarding procedure (#42)', diagnostic)
                    self.assertIn(b'--owner bootstrap [--json] bootstrap personal-workspace', diagnostic)
                    self.check_help(invoke(*lookup(owner)))

    def test_bootstrap_personal_workspace_help_shows_authorized_owner_mode(self):
        topic = ('bootstrap', 'personal-workspace')
        text = ' '.join(self.check_help(invoke('help', *topic)).split())
        self.assertIn('Usage: confluxor local [--profile NAME] --owner bootstrap [--json] bootstrap personal-workspace', text)
        self.assertEqual(text, ' '.join(self.check_help(invoke(
            'local', '--profile', 'missing-profile', '--owner', 'bootstrap', '--json', *topic, '--help')).split()))
        self.assertIn('already authorized for onboarding', text)
        self.assertIn('approved onboarding procedure (#42) or contact your deployment administrator', text)

    def test_representative_examples_and_ranges(self):
        cases = [
            (('project', 'create', 'personal', 'Example', UUID), 'VISIBILITY'),
            (('workspace', 'list', '--after', UUID, '--limit', '100', '--poll', '20'), '--after UUID'),
            (('task', 'show', UUID), 'TASK'),
            (('run', 'intent', UUID, OTHER, '1', 'Analyze', UUID, 'prompt', 'missing.txt'), 'PROMPT_FILE'),
            (('run', 'intent', UUID, OTHER, '1', 'Assist', UUID, 'task', OTHER, 'rev-1'), 'TASK_REVISION'),
            (('platform', 'provider-config', 'input-limits', 'set', UUID, '0', 'demo', '1', '65536'), 'WORDS BYTES'),
            (('platform', 'allocation', 'metered', 'create', UUID, '0', OTHER, '1.000001'), 'AMOUNT'),
            (('platform', 'allocation', 'prepaid', 'reverse', UUID, '0', '1'), 'SOURCE_VERSION'),
            (('report', 'self', '2026-12-14'), 'Monday'),
        ]
        for args, expected in cases:
            with self.subTest(args=args):
                text = self.check_help(invoke(*MANAGED, *args, '--help'))
                self.assertIn(expected, ' '.join(text.split()))
                # An accepted command reaches only credential ingestion, whose stdin
                # is already closed. No bearer, profile, membership call or Worker.
                result = invoke(*MANAGED, *args)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(b'Credential input unavailable', result.stdout + result.stderr)

    def test_local_and_managed_launcher_syntax_matches_dispatch(self):
        program = (ROOT / 'tools' / 'ConfluxorCli' / 'Program.cs').read_text()
        root = self.check_help(invoke('--help'))
        local_help = self.check_help(invoke('local', '--help'))
        rendered = {
            'local': help_syntax_shapes(root, 'Local launcher'),
            '--origin': help_syntax_shapes(root, 'Managed launcher'),
        }
        self.assertEqual(rendered['local'], help_syntax_shapes(local_help, 'Usage'))

        def assert_coverage(source):
            actual = command_launcher_shapes(source)
            for launcher, documented in rendered.items():
                self.assertFalse(actual[launcher] - documented,
                                 f'Undocumented launcher forms: {sorted(actual[launcher] - documented)}')
                self.assertFalse(documented - actual[launcher],
                                 f'Help forms absent from launcher: {sorted(documented - actual[launcher])}')

        assert_coverage(program)
        for original, changed in [
            ('["--owner", "bootstrap", .. var ownerCommand]',
             '["--owner", "bootstrap" or "exception", .. var ownerCommand]'),
            ('var scoped = args is ["--origin", _, "--workspace", _, ..];',
             'var scoped = args is ["--origin", _, "--workspace" or "--tenant", _, ..];'),
        ]:
            mutated = program.replace(original, changed, 1)
            self.assertNotEqual(mutated, program)
            with self.assertRaisesRegex(AssertionError, 'Undocumented launcher forms'):
                assert_coverage(mutated)

    def test_local_and_managed_launcher_flag_order_on_exact_binary(self):
        command = ('workspace', 'list', '--limit', '1')
        local_options = (('--profile', 'missing-profile'), ('--owner', 'bootstrap'), ('--json',))
        managed_options = (('--loopback-ca', '/not-read.pem'), MANAGED[:2], MANAGED[2:4],
                           ('--token-stdin',), ('--json',))
        for options in product(((), local_options[0]), ((), local_options[1]), ((), local_options[2])):
            vector = ('local', *(word for option in options for word in option), *command)
            with self.subTest(vector=vector):
                self.check_help(invoke('help', *vector))
                self.check_help(invoke(*vector, '--help'))
        for ca, scope, json_flag in product(((), managed_options[0]), ((), managed_options[2]), ((), managed_options[4])):
            vector = (*ca, *managed_options[1], *scope, *managed_options[3], *json_flag, *command)
            with self.subTest(vector=vector):
                self.check_help(invoke('help', *vector))
                self.check_help(invoke(*vector, '--help'))
        for launcher, options in [(('local',), local_options), ((), managed_options)]:
            # Swap each adjacent pair in the fully populated launcher. Offline
            # lookup must not interpret the reordered flags as a valid command.
            for index in range(len(options) - 1):
                reordered = list(options)
                reordered[index], reordered[index + 1] = reordered[index + 1], reordered[index]
                vector = (*launcher, *(word for option in reordered for word in option), *command)
                with self.subTest(vector=vector):
                    result = invoke('help', *vector)
                    self.assertEqual(result.returncode, 2, result)
                    self.assertNotIn(b'Usage:', result.stdout)
                    self.assertIn(b'Usage:', result.stderr)

    def test_catalog_matches_routes_and_printed_examples(self):
        cli = ROOT / 'tools' / 'ConfluxorCli'
        catalog = (cli / 'CommandHelp.cs').read_text()
        topics = {}
        for path, kind, _ in catalog_rows(catalog):
            topics.setdefault(path, []).append(kind)
        program = (cli / 'Program.cs').read_text()
        launchers = {route[2] if route[0] == '--loopback-ca' else route[0]
                     for route in launcher_shapes(program)}
        catalog_launchers = {path for path, kinds in topics.items() if 'L' in kinds}
        self.assertEqual(catalog_launchers, launchers)
        session_controls = prompt_control_shapes(catalog)
        self.assertEqual({path for path, kinds in topics.items() if 'T' in kinds}, session_controls)
        self.assertFalse(session_controls & REQUESTS.keys())
        self.assertEqual(set(topics), set(REQUESTS) | launchers | session_controls)
        self.assertFalse(LEAF_OPERANDS.keys() - REQUESTS.keys(), 'Unknown topic in positional fixture')
        self.assertEqual({path: len(kinds) for path, kinds in topics.items() if len(kinds) != 1},
                         {'run history': 2, 'run intent': 3})

        client = (cli / 'EngineerClient.cs').read_text()
        allocation = (cli / 'FundingAllocation.cs').read_text()
        stop_policy = (cli / 'StopPolicyPlan.cs').read_text()
        self.assert_route_coverage(catalog, client, allocation, stop_policy)

        # Prove that an existing topic does not cover a different arity,
        # a literal after a positional operand, or a new variadic form.
        for extra in ('var project', 'var project, "snapshot"', '.. var tail'):
            with self.subTest(undocumented=extra):
                changed = client.replace('case ["project", "list"]:',
                                         f'case ["project", "list", {extra}]:\n                case ["project", "list"]:', 1)
                with self.assertRaisesRegex(AssertionError, 'Undocumented client forms'):
                    self.assert_route_coverage(catalog, changed, allocation, stop_policy)

        changed_allocation = allocation.replace(
            '                default:',
            '                case ("preview", [var account]) when Id(account, out _):\n'
            '                    break;\n                default:', 1)
        self.assertNotEqual(changed_allocation, allocation)
        with self.assertRaisesRegex(AssertionError, r'Undocumented client forms: .*allocation.*preview'):
            self.assert_route_coverage(catalog, client, changed_allocation, stop_policy)

        with tempfile.TemporaryDirectory(prefix='confluxor-cli-parity-') as directory:
            workspace = Path(directory)
            probe = build_probe(workspace)
            by_width = {}
            for width in (72, 100, 40):
                printed = probe(width=width, topics=[topic.split() for topic in topics], vectors=[])
                displayed = {}
                rendered_launchers = {}
                for topic, text in zip(topics, printed['help'], strict=True):
                    if topic in launchers:
                        rendered_launchers[topic] = text
                    examples = shell_examples(text, width)
                    self.assertEqual(len(examples), len(topics[topic]), (width, topic, text))
                    if topic in session_controls:
                        self.assertEqual(examples, [[topic]])
                        self.assertEqual(re.findall(r'^Usage: (.+)$', text, re.M), [topic])
                        self.assertNotRegex(text, r'(?m)^(?:Local|Managed) usage:')
                    elif topic not in launchers:
                        self.assert_leaf_synopses(topic, text, examples)
                    if topic == 'task list' and width == 72:
                        # Remove an option from Usage only. Leave the managed
                        # synopsis, option prose, examples and executable intact.
                        mutated, count = re.subn(r'\s+\[--poll\s+1\.\.20\]', '', text, count=1)
                        self.assertEqual(count, 1)
                        self.assertEqual(shell_examples(mutated, width), examples)
                        with self.assertRaisesRegex(AssertionError, 'task list Usage:'):
                            self.assert_leaf_synopses(topic, mutated, examples)
                    if width == 72:
                        # Change only the managed synopsis, leaving the command,
                        # examples, and parser untouched. Check both directions.
                        launcher_mutations = {
                            'task show': (r'(--workspace\s+UUID)', r'[\1]'),
                            'workspace list': (r'\[(--workspace\s+UUID)\]', r'\1'),
                            'run export-intent': (r'(--loopback-ca\s+PEM)', r'[\1]'),
                            'task list': (r'\[(--loopback-ca\s+PEM)\]', r'\1'),
                        }
                        if topic in launcher_mutations:
                            pattern, replacement = launcher_mutations[topic]
                            synopsis = r'^Managed usage: [^\n]+(?:\n  [^\n]+)*'
                            mutated, count = re.subn(synopsis, lambda match: re.sub(pattern, replacement, match[0]),
                                                     text, count=1, flags=re.M)
                            self.assertEqual(count, 1)
                            self.assertNotEqual(mutated, text)
                            self.assertEqual(shell_examples(mutated, width), examples)
                            with self.assertRaisesRegex(AssertionError, 'Managed usage: launcher prefix'):
                                self.assert_leaf_synopses(topic, mutated, examples)
                    if width == 72 and topic in {'task show', 'workspace', 'bootstrap personal-workspace'}:
                        label = 'Local usage' if topic == 'workspace' else 'Usage'
                        owner = r'--owner\s+bootstrap\s+' if topic == 'bootstrap personal-workspace' else ''
                        # Remove only the rendered local launcher, not the example or parser route.
                        mutated, count = re.subn(
                            rf'^{label}: confluxor\s+local\s+\[--profile\s+NAME\]\s+{owner}\[--json\]\s+',
                            f'{label}: ', text, count=1, flags=re.M)
                        self.assertEqual(count, 1)
                        self.assertEqual(shell_examples(mutated, width), examples)
                        with self.assertRaisesRegex(AssertionError, rf'{topic} {label}: launcher prefix'):
                            self.assert_leaf_synopses(topic, mutated, examples)
                    if topic == 'run intent' and width == 72:
                        # Corrupt only the displayed Usage forms. Parser, catalog,
                        # managed syntax and executable examples are unchanged.
                        usage = r'^Usage: [^\n]+(?:\n  [^\n]+)*'
                        for pattern, replacement in [
                            (r'\bPROJECT(\s+)PROFILE\b', r'PROFILE\1PROJECT'),
                            (r'\bTASK_REVISION\b', '[TASK_REVISION]'),
                        ]:
                            mutated = re.sub(usage, lambda match: re.sub(pattern, replacement, match[0]),
                                             text, flags=re.M)
                            self.assertNotEqual(mutated, text)
                            self.assertEqual(shell_examples(mutated, width), examples)
                            with self.assertRaisesRegex(AssertionError, 'run intent Usage: positional'):
                                self.assert_leaf_synopses(topic, mutated, examples)
                    displayed[topic] = examples
                by_width[width] = displayed
                self.assert_launcher_coverage(program, rendered_launchers)
            mutations = [
                program.replace('if (args is ["login" or "issuer-check" or "local-login", ..])',
                                'if (args is ["login" or "issuer-check" or "local-login" or "verify-issuer", ..])', 1)
                       .replace('if (args is ["login" or "issuer-check", var path, .. var issuerTrust]',
                                'if (args is ["login" or "issuer-check" or "verify-issuer", var path, .. var issuerTrust]', 1),
                program.replace('issuerTrust is ([] or ["--issuer-ca", _])',
                                'issuerTrust is ([] or ["--issuer-ca", _] or ["--issuer-ca", _, "--extra-ca", _])', 1),
            ]
            for mutated in mutations:
                self.assertNotEqual(mutated, program)
                with self.assertRaisesRegex(AssertionError, 'Undocumented launcher forms'):
                    self.assert_launcher_coverage(mutated, rendered_launchers)
            self.assertEqual(by_width[72], by_width[100])
            self.assertEqual(by_width[72], by_width[40])
            cases = []
            for topic, examples in by_width[72].items():
                if topic in launchers:
                    words, = examples
                    self.check_help(invoke('help', *words[1:]))
                    continue
                if topic in session_controls:
                    # These examples are replayed through the prompt, not EngineerClient.
                    continue
                for words in examples:
                    if topic == 'bootstrap personal-workspace':
                        self.assertEqual(words[:4], ['confluxor', 'local', '--owner', 'bootstrap'])
                        self.check_help(invoke('help', *words[1:]))
                        args = words[4:]
                    else:
                        args = words[2:] if words[:2] == ['confluxor', 'local'] else words
                    self.assertEqual(args[:len(topic.split())], topic.split())
                    cases.append((args, None, None))
                    signature = REQUESTS[topic]
                    if topic in {'workspace', 'logout'}:
                        for count in ('1', '2'):
                            cases.append(([*args, '--poll', count], 'invalid-command', 400))
                    else:
                        cases.append(([*args, '--poll', '1'], None, None))
                        if signature.startswith('GET '):
                            for count in ('2', '20'):
                                cases.append(([*args, '--poll', count], None, None))
                        elif signature.startswith('GATE '):
                            # The one-shot gate still wins, but the complete
                            # help target must reject this write poll count.
                            cases.append(([*args, '--poll', '2'], None, None))
                        elif topic != 'questions answer' and not (topic == 'run intent' and args[-2] == 'prompt'):
                            # File-backed writes with --poll 2 have their own
                            # matrix: preflight defers to file validation.
                            cases.append(([*args, '--poll', '2'], 'invalid-poll', 400))
                    excluded = len(args) == 1 or topic in {'project create', 'project set-member', 'project save-profile', 'run intent'}
                    supported = PAGE_FLAGS.get((topic, len(args)), ())
                    for flag, value in PAGE_VALUES.items():
                        if flag in supported:
                            cases.append(([*args, flag, value], None, None))
                            cases.append(([*args, flag, value, '--poll', '1'], None, None))
                            cases.append(([*args, '--poll', '1', flag, value], 'invalid-pagination', 400))
                        else:
                            cases.append(([*args, flag, value], 'invalid-command' if excluded else 'invalid-pagination', 400))
            cases.extend((args, status, http) for args, status, http, _ in PARSER_ERRORS)
            cases.extend((args, None, None) for args in STOP_LITERAL)
            cases.extend((args[:-1], None, None) for args in STOP_DUPLICATES)
            cases.extend((args, 'unavailable-or-invalid-input', 503) for args in STOP_DUPLICATES)
            cases.extend((args, None, None) for args in ACCEPTED_VARIANTS)
            cases.extend((args, status, http) for args, status, http in ENCODER_ERRORS)
            cases.extend(operand_boundaries())
            payload = probe(topics=[], vectors=[list(args) for args, _, _ in cases])
            self.assertIn('--version', self.check_help(invoke('--help')))
            version = invoke('--version')
            self.assertEqual((version.returncode, version.stderr), (0, b''), version)
            self.assertTrue(payload['informationalVersion'].strip())
            self.assertEqual(version.stdout.decode().splitlines(), [payload['informationalVersion']])
            for (args, status, http), observed in zip(cases, payload['vectors'], strict=True):
                with self.subTest(args=args):
                    if status is not None:
                        self.assertEqual(observed['check'], status)
                        self.assertEqual(observed['helpExit'], 2)
                        self.assertEqual(observed['helpOut'], '')
                        self.assertIn('Usage:', observed['helpError'])
                        self.assertEqual(observed['exit'], 2)
                        self.assertEqual(observed['result'], envelope(status, http))
                        self.assertEqual(observed['requests'], [])
                        continue
                    self.assertIsNone(observed['check'])
                    interactive = REQUESTS[' '.join(args[:2])].startswith('GATE ') if ' '.join(args[:2]) in REQUESTS else False
                    if interactive and list(args[-2:]) == ['--poll', '2']:
                        self.assertEqual(observed['helpExit'], 2)
                        self.assertEqual(observed['helpOut'], '')
                        self.assertIn('Unknown help topic or invalid arguments', observed['helpError'])
                        self.assertIn('Usage:', observed['helpError'])
                    else:
                        self.assertEqual(observed['helpExit'], 0)
                        self.assertIn('Usage:', observed['helpOut'])
                        self.assertEqual(observed['helpError'], '')
                    self.check_request(args, observed)

    def assert_leaf_synopses(self, topic, text, examples):
        # Use independent request, positional and pagination fixtures, not the
        # catalog rows. Examples are used only to select the paging contract
        # by arity (the two history forms have different cursor types).
        positions = [f'{topic} {tail}'.rstrip() for tail in LEAF_OPERANDS.get(topic, [''])]
        signature = REQUESTS[topic]
        session_control = topic in {'workspace', 'logout'}
        labels = ('Usage',) if signature.startswith('GATE ') else (
            ('Usage', 'Local usage', 'Managed usage') if session_control else ('Usage', 'Managed usage'))
        expected_by_form = []
        for words in examples:
            if words[:4] == ['confluxor', 'local', '--owner', 'bootstrap']:
                words = words[4:]
            elif words[:2] == ['confluxor', 'local']:
                words = words[2:]
            spelling = {
                '--after': '--after UUID', '--after-version': '--after-version VERSION',
                '--before': '--before POSITIVE_CURSOR',
                '--limit': '--limit 1..25' if topic == 'observe run-governance' else '--limit 1..100',
            }
            options = [spelling[flag] for flag in PAGE_FLAGS.get((topic, len(words)), ())]
            if not session_control:
                options.append('--poll 1..20' if signature.startswith('GET ') else '--poll 1')
            expected_by_form.append(options)

        for label in ('Usage', 'Local usage', 'Managed usage'):
            synopses = re.findall(rf'^{label}: (?!confluxor help )([^\n]+(?:\n  [^\n]+)*)', text, re.M)
            expected = expected_by_form if label in labels else []
            self.assertEqual(len(synopses), len(expected), f'{topic} {label}: synopsis count')
            for synopsis, options, positional in zip(synopses, expected, positions if label in labels else [], strict=True):
                syntax = ' '.join(synopsis.split())
                rendered = re.findall(r'\[(--(?:after-version|after|before|limit|poll)\s+[^\]]+)\]', syntax)
                self.assertEqual(rendered, options, f'{topic} {label}: {syntax}')
                if options:
                    suffix = ''.join(f' [{option}]' for option in options)
                    self.assertTrue(syntax.endswith(suffix), f'{topic} {label}: options must follow operands')
                    syntax = syntax[:-len(suffix)]
                if label == 'Managed usage':
                    origin = ('--loopback-ca PEM --origin LOOPBACK_HTTPS_ORIGIN' if topic in MANAGED_PRIVATE_CA
                              else '[--loopback-ca PEM] --origin HTTPS_ORIGIN')
                    scope = '[--workspace UUID]' if topic in MANAGED_WORKSPACE_OPTIONAL else '--workspace UUID'
                    prefix = f'confluxor {origin} {scope} --token-stdin [--json] '
                    self.assertTrue(syntax.startswith(prefix),
                                    f'{topic} Managed usage: launcher prefix must be {prefix!r}; got {syntax!r}')
                    syntax = syntax[len(prefix):]
                elif label == 'Local usage' or not (session_control or signature.startswith('GATE ')):
                    owner = '--owner bootstrap ' if topic == 'bootstrap personal-workspace' else ''
                    prefix = f'confluxor local [--profile NAME] {owner}[--json] '
                    self.assertTrue(syntax.startswith(prefix),
                                    f'{topic} {label}: launcher prefix must be {prefix!r}; got {syntax!r}')
                    syntax = syntax[len(prefix):]
                self.assertEqual(syntax, positional, f'{topic} {label}: positional syntax')

    def assert_launcher_coverage(self, program, rendered):
        routes = launcher_shapes(program)
        documented = set()
        for topic, text in rendered.items():
            documented.update(help_syntax_shapes(text, 'Usage'))
        self.assertFalse(routes - documented, f'Undocumented launcher forms: {sorted(routes - documented)}')
        self.assertFalse(documented - routes, f'Help forms absent from launcher: {sorted(documented - routes)}')

    def assert_route_coverage(self, catalog, client, allocation, stop_policy):
        documented = set()
        selector_operands = {
            'VISIBILITY': ('personal', 'shared'), 'MEMBER_ACTION': ('grant', 'revoke'),
            'MODE': ('Analyze', 'Assist', 'Build'),
            'FUNDING': ('MeteredMonetary', 'PrepaidMonetaryCredit'),
        }
        for path, kind, parameters in catalog_rows(catalog):
            if kind in {'L', 'T'}:
                continue
            fields = [(word,) for word in path.split()]
            for parameter in parameters.split():
                if parameter.endswith('?'):
                    fields.append(('', '_'))
                elif parameter.endswith('*'):
                    fields.append(('*',))
                else:
                    fields.append(selector_operands.get(parameter, ('_',) if parameter.isupper() else (parameter,)))
            documented.update(tuple(filter(None, shape)) for shape in product(*fields))
        routes = client_shapes(client, allocation, stop_policy)
        self.assertGreater(len(routes), 80)
        self.assertFalse(routes - documented, f'Undocumented client forms: {sorted(routes - documented)}')
        self.assertFalse(documented - routes, f'Help forms absent from client: {sorted(documented - routes)}')

    def test_waiting_read_retries_but_write_does_not(self):
        read = ('task', 'list')
        write = ('run', 'cancel', UUID, OTHER)
        cases = [
            (read, '1', 3, 'waiting', 202, 1, 'GET', '/backlog'),
            (read, '2', 0, 'ok', 200, 2, 'GET', '/backlog'),
            (write, '1', 3, 'waiting', 202, 1, 'POST', f'/backlog/{UUID}/runs/{OTHER}/cancel'),
            (write, '2', 2, 'invalid-poll', 400, 0, 'POST', f'/backlog/{UUID}/runs/{OTHER}/cancel'),
        ]
        vectors = [[*args, '--poll', count] for args, count, *_ in cases]
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-waiting-') as directory:
            probe = build_probe(Path(directory))
            payload = probe(topics=[], vectors=vectors, waitFirst=True)
        for (args, count, code, status, http, requests, method, path), observed in zip(cases, payload['vectors'], strict=True):
            with self.subTest(args=args, count=count):
                rejected = status == 'invalid-poll'
                self.assertEqual(observed['check'], status if rejected else None)
                self.assertEqual(observed['helpExit'], 2 if rejected else 0)
                self.assertEqual(observed['exit'], code)
                self.assertEqual(observed['result'], envelope(status, http))
                self.assertEqual([(request['method'], request['target']) for request in observed['requests']],
                                 [(method, f'/api/v1/workspaces/{UUID}' + path)] * requests)

    def test_session_help_and_malformed_commands_do_not_dispatch_or_prompt(self):
        topics = ('candidate approve', 'run apply-intent', 'report outcome')
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-session-help-') as directory:
            probe = build_probe(Path(directory))
            for local in (False, True):
                for topic in topics:
                    with self.subTest(topic=topic, local=local):
                        malformed = (f'{topic} {UUID} "two words.json"' if topic == 'report outcome'
                                     else f'{topic} bad-id')
                        observed = probe(localSession=local, sessionLines=[
                            f'help {topic}', f'{topic} --help', malformed, 'exit',
                        ])
                        self.assertEqual(observed['exit'], 0)
                        self.assertFalse(observed['signedIn'])
                        self.assertEqual(observed['requests'], [])
                        self.assertEqual(observed['stdout'].count('Usage: ' + topic), 2)
                        self.assertIn('STATUS\tinvalid-command\nHTTP\t400\n', observed['stdout'])
                        self.assertIn('Usage: ' + topic, observed['diagnostic'])
                        self.assertEqual(observed['diagnostic'].count('confluxor> '), 4)
                        # The fixed prompt prefix is written without a newline.
                        # Check actual confirmation lines, not the help prose.
                        diagnostic = observed['diagnostic'].replace('confluxor> ', '')
                        self.assertNotRegex(diagnostic, r'(?m)^(?:'
                                            r'Confirm this exact local delivery by typing the complete candidate digest:'
                                            r'|Review the manifest above\. To approve only this exact publication, type its full digest:'
                                            r'|Confirm the reviewed outcome for task .+\. Type (?:Accepted|Rejected|Cancelled); this does not approve publication:'
                                            r')$')

            observed = probe(sessionLines=[f'run apply-intent {OTHER} {SHA.upper()}',
                                           SHA.upper(), 'logout'], interactiveResponses={})
            self.assertEqual(observed['exit'], 0)
            self.assertFalse(observed['signedIn'])
            self.assertIn('typing the complete candidate digest', observed['diagnostic'])
            self.assertIn('STATUS\tsigned-out\nHTTP\t0\n', observed['stdout'])
            request, = observed['requests']
            self.assertEqual((request['method'], request['target']),
                             ('POST', f'/api/v1/workspaces/{UUID}/engineering/intents/{OTHER}/candidate/{SHA.upper()}/apply'))

    def test_complete_session_help_requires_a_selected_workspace(self):
        lookup = lambda command: [f'help {command}', f'{command} --help', f'{command} -h']
        scoped = [f'task show {OTHER}', 'project list --limit 1 --poll 2',
                  f'run export-intent {OTHER} --poll 1', f'candidate approve {OTHER} {THIRD}']
        available = ['task show', 'run export-intent', 'candidate approve',
                     'workspace list --limit 1 --poll 2', f'workspace {UUID}',
                     f'observe exception-history {UUID} {OTHER}', 'platform finance']
        guidance = ('No workspace is selected. Run workspace list to find an authorized workspace, '
                    'then run workspace WORKSPACE with its UUID.')
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-session-workspace-') as directory:
            probe = build_probe(Path(directory))
            for local in (False, True):
                for command in scoped:
                    with self.subTest(local=local, command=command):
                        result = probe(localSession=local, sessionUnselected=True,
                                       sessionLines=[*lookup(command), 'exit'])
                        self.assertEqual(result['exit'], 0)
                        self.assertFalse(result['signedIn'])
                        self.assertEqual(result['requests'], [])
                        self.assertEqual(result['stdout'], '')
                        diagnostic = ' '.join(result['diagnostic'].split())
                        self.assertEqual(diagnostic.count(guidance), 3)
                        self.assertEqual(diagnostic.count('Usage:'), 3)
                        self.assertNotIn('Export requires a session connected', diagnostic)
                with self.subTest(local=local, workspace_free_or_topic=True):
                    lines = [line for command in available for line in lookup(command)]
                    result = probe(localSession=local, sessionUnselected=True, sessionLines=[*lines, 'logout'])
                    self.assertEqual(result['exit'], 0)
                    self.assertFalse(result['signedIn'])
                    self.assertEqual(result['requests'], [])
                    workspace_lookups = lookup(f'workspace {UUID}')
                    synopses = [line for line in result['stdout'].splitlines() if line.startswith('Usage:')]
                    for synopsis in ('Usage: confluxor help workspace [TOPIC ...]', 'Usage: workspace WORKSPACE'):
                        self.assertEqual(synopses.count(synopsis), len(workspace_lookups))
                    # workspace and platform finance are each both a command and a group.
                    finance_lookups = lookup('platform finance')
                    self.assertEqual(synopses.count('Usage: confluxor help platform finance [TOPIC ...]'), len(finance_lookups))
                    self.assertEqual(len(synopses), len(lines) + len(workspace_lookups) + len(finance_lookups))
                    self.assertTrue(result['stdout'].endswith('STATUS\tsigned-out\nHTTP\t0\n'))
                    self.assertNotIn('Usage:', result['diagnostic'])
                    self.assertNotIn('No workspace is selected', result['diagnostic'])
                with self.subTest(local=local, workspace_changes=True):
                    command = scoped[0]
                    result = probe(localSession=local, sessionUnselected=True, sessionHttpStatus=200,
                                   sessionLines=[f'help {command}', f'workspace {UUID}', f'{command} --help', 'exit'])
                    self.assertEqual(result['exit'], 0)
                    request, = result['requests']
                    self.assertEqual((request['method'], request['target']),
                                     ('GET', f'/api/v1/workspaces/{UUID}/membership'))
                    self.assertEqual(result['stdout'].count('Usage:'), 1)
                    self.assertEqual(' '.join(result['diagnostic'].split()).count(guidance), 1)
                for command in scoped:
                    with self.subTest(local=local, ordinary_command=command):
                        result = probe(localSession=local, sessionUnselected=True,
                                       sessionLines=[command, 'logout'])
                        self.assertEqual(result['exit'], 0)
                        self.assertFalse(result['signedIn'])
                        self.assertEqual(result['requests'], [])
                        self.assertEqual(result['stdout'], 'STATUS\tworkspace-required\nHTTP\t400\n'
                                                           'STATUS\tsigned-out\nHTTP\t0\n')
                        diagnostic = ' '.join(result['diagnostic'].split())
                        self.assertEqual(diagnostic.count(guidance), 1)
                        self.assertIn('Usage:', diagnostic)
                        self.assertNotIn('verify the task ID', diagnostic)
                        self.assertNotIn('Export requires a session connected', diagnostic)
                        self.assertEqual(result['diagnostic'].count('confluxor> '), 2)

    def test_exit_help_is_session_only_and_does_not_end_the_session(self):
        text = self.check_help(invoke('help', 'exit'))
        guidance = ' '.join(text.split())
        self.assertIn('Usage: exit', guidance)
        self.assertIn('Unlike logout, exit is only a prompt command.', guidance)
        self.assertNotIn('Local usage:', text)
        self.assertNotIn('Managed usage:', text)
        (session, (example,)), = example_blocks(text)
        self.assertTrue(session)
        self.assertEqual(example.strip(), 'exit')
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-session-exit-') as directory:
            probe = build_probe(Path(directory))
            for local in (False, True):
                with self.subTest(local=local):
                    result = probe(localSession=local, sessionUnselected=True,
                                   sessionLines=['help exit', 'exit --help', 'exit -h',
                                                 'help ExIt', 'eXIT --help', 'EXIT -h', 'help logout',
                                                 example.upper(), 'logout'])
                    self.assertEqual(result['exit'], 0)
                    self.assertFalse(result['signedIn'])
                    self.assertEqual(result['requests'], [])
                    self.assertEqual(result['stdout'].splitlines().count('Usage: exit'), 6)
                    self.assertIn('Usage: logout', result['stdout'])
                    self.assertNotIn('STATUS\t', result['stdout'])
                    self.assertNotIn('Usage:', result['diagnostic'])
                    self.assertEqual(result['diagnostic'].count('confluxor> '), 8)
        for prefix in (MANAGED, ('local', '--profile', 'Not-a-profile', '--json')):
            for args in (('help', *prefix, 'exit'), (*prefix, 'exit', '--help')):
                with self.subTest(args=args):
                    result = invoke(*args)
                    self.assertEqual((result.returncode, result.stdout), (2, b''))
                    self.assertIn(b'not as a one-shot command', result.stderr)
                    self.assertIn(b'Usage: exit', result.stderr)
            ordinary = invoke(*prefix, 'exit')
            self.assertEqual(ordinary.returncode, 2, ordinary)
            self.assertEqual(json.loads(ordinary.stdout), envelope('invalid-command', 400))

    def test_complete_session_export_help_requires_private_loopback(self):
        topic = 'run export-intent'
        target = f'{topic} {OTHER} --poll 1'
        lines = [f'help {topic}', f'{topic} --help', f'help {target}',
                 f'{target} --help', f'{target} -h', 'exit']
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-session-export-') as directory:
            probe = build_probe(Path(directory))
            for local, origin, ca in product((False, True),
                                             ('https://127.0.0.1:1/', 'https://example.invalid/'), (False, True)):
                with self.subTest(local=local, origin=origin, private_ca=ca):
                    observed = probe(localSession=local, sessionLines=lines, origin=origin, privateLoopback=ca)
                    self.assertEqual(observed['exit'], 0)
                    self.assertFalse(observed['signedIn'])
                    self.assertEqual(observed['requests'], [])
                    eligible = ca and origin == 'https://127.0.0.1:1/'
                    usage = 'Usage: confluxor local [--profile NAME] [--json] run export-intent INTENT_OPERATION'
                    self.assertEqual(' '.join(observed['stdout'].split()).count(usage), 5 if eligible else 2)
                    diagnostic = ' '.join(observed['diagnostic'].split())
                    self.assertEqual(diagnostic.count(usage), 0 if eligible else 3)
                    self.assertEqual(diagnostic.count('Export requires a session connected to the private HTTPS loopback management endpoint using the approved management CA.'),
                                     0 if eligible else 3)
                    self.assertNotIn('STATUS\t', observed['stdout'])

    def test_session_failure_recovery_keeps_result_and_does_not_retry(self):
        show = ('task', 'show', UUID, '--poll', '20')
        cancel = ('run', 'cancel', UUID, OTHER, '--poll', '1')
        root = f'/api/v1/workspaces/{UUID}/backlog/{UUID}'
        verify_task = 'Use task list in the intended authorized workspace to verify the task ID.'
        status_check = 'Check the current status and revision using a read-only command'
        cases = [
            (show, 'GET', root, 403, 'denied', 5, verify_task),
            (show, 'GET', root, 404, 'not-found-or-denied', 2, verify_task),
            (show, 'GET', root, 401, 'sign-in-required', 5,
             'Open a new session with the approved launcher to sign in again.'),
            (cancel, 'POST', f'{root}/runs/{OTHER}/cancel', 409, 'conflict', 4, status_check),
        ]
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-session-denial-') as directory:
            probe = build_probe(Path(directory))
            for local, (command, method, target, http, status, failure_exit, recovery) in product((False, True), cases):
                with self.subTest(local=local, http=http):
                    observed = probe(localSession=local, sessionHttpStatus=http,
                                     sessionLines=[' '.join(command), 'logout'])
                    self.assertFalse(observed['signedIn'])
                    request, = observed['requests']
                    self.assertEqual((request['method'], request['target']), (method, target))
                    diagnostic = ' '.join(observed['diagnostic'].split())
                    self.assertIn('Usage: confluxor local [--profile NAME] [--json] ' + ' '.join(command[:2]), diagnostic)
                    self.assertIn(recovery, diagnostic)
                    signed_out_by_service = http == 401
                    expected = f'STATUS\t{status}\nHTTP\t{http}\n'
                    if not signed_out_by_service:
                        expected += 'STATUS\tsigned-out\nHTTP\t0\n'
                    else:
                        self.assertNotIn(verify_task, diagnostic)
                    self.assertEqual(observed['stdout'], expected)
                    self.assertEqual(observed['exit'], failure_exit if signed_out_by_service else 0)
                    self.assertEqual(observed['diagnostic'].count('confluxor> '), 1 if signed_out_by_service else 2)

                    if http not in (401, 409):
                        continue
                    one_shot, = probe(topics=[], vectors=[command], localExecution=local, httpStatus=http)['vectors']
                    self.assertEqual(one_shot['exit'], failure_exit)
                    self.assertEqual(json.loads(one_shot['stdout']), envelope(status, http))
                    request, = one_shot['requests']
                    self.assertEqual((request['method'], request['target']), (method, target))
                    diagnostic = ' '.join(one_shot['executionError'].split())
                    self.assertIn('Usage: confluxor local [--profile NAME] [--json] ' + ' '.join(command[:2]), diagnostic)
                    if http == 401:
                        self.assertIn('Sign in again with the approved local launcher' if local else
                                      'Obtain a fresh authorized credential and supply it on redirected stdin', diagnostic)
                        self.assertNotIn(verify_task, diagnostic)
                    else:
                        self.assertIn(status_check, diagnostic)

    def test_prompt_and_launcher_argument_guidance(self):
        for topic in [('project', 'create'), ('project', 'save-profile'), ('workspace', 'rename'),
                      ('platform', 'create-workspace'), ('bootstrap', 'personal-workspace')]:
            with self.subTest(topic=topic):
                text = ' '.join(self.check_help(invoke('help', *topic)).split())
                self.assertIn('On a launcher command line, use shell quoting', text)
                self.assertIn('arguments are split on spaces and quotes are not interpreted', text)
        text = self.check_help(invoke('help', 'report', 'outcome'))
        guidance = ' '.join(text.split())
        self.assertIn('Use values and paths without spaces.', guidance)
        command, = shell_examples(text, 72)
        self.assertEqual(command[-1], 'outcome.json')

    def test_request_assertions_detect_swapped_distinct_operands(self):
        other_digest = 'b' * 64
        imported_task = '44444444-4444-4444-8444-444444444444'
        cases = [
            ((*GOV[:8], other_digest, GOV[9]), (6, 8)),
            (('platform', 'validate-credential', UUID, SHA, OTHER, other_digest), (3, 5)),
            (('platform', 'verify-credential-custody', UUID, SHA, OTHER, other_digest), (3, 5)),
            (('run', 'intent', UUID, OTHER, '1', 'Build', THIRD, 'task', imported_task, 'revision-2'), (2, 8)),
        ]
        vectors = []
        for command, (left, right) in cases:
            self.assertNotEqual(command[left], command[right])
            swapped = list(command)
            swapped[left], swapped[right] = swapped[right], swapped[left]
            vectors.extend([command, swapped])
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-operand-order-') as directory:
            observed = build_probe(Path(directory))(topics=[], vectors=vectors)['vectors']
        for command, actual, swapped in zip(vectors[::2], observed[::2], observed[1::2], strict=True):
            with self.subTest(command=command):
                for result in (actual, swapped):
                    self.assertIsNone(result['check'])
                    self.assertEqual(result['helpExit'], 0)
                    self.assertEqual(result['result'], envelope('not-found-or-denied', 404))
                    self.assertEqual(len(result['requests']), 1)
                self.check_request(command, actual)
                # Model an adapter swapping inputs only on the dispatch side:
                # leave the independent argv and direct encoder oracle intact.
                mutated = dict(actual, requests=swapped['requests'])
                with self.assertRaises(AssertionError):
                    self.check_request(command, mutated)

    def test_interactive_examples_review_confirm_and_write(self):
        topics = [['candidate', 'approve'], ['run', 'apply-intent'], ['report', 'outcome']]
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-interactive-') as directory:
            workspace = Path(directory)
            probe = build_probe(workspace)
            rendered = probe(width=40, topics=topics, vectors=[])['help']
            for topic, text in zip(topics, rendered, strict=True):
                (session, (displayed_line,)), = example_blocks(text)
                self.assertTrue(session)
                command, = shell_examples(text, 40)
                self.assertEqual(command[:2], topic)
                root = f'/api/v1/workspaces/{UUID}'
                responses = {}
                body = None
                if topic == ['candidate', 'approve']:
                    _, _, task, run = command
                    base = f'{root}/backlog/{task}/runs/{run}/candidate'
                    diff, report, digest = 'b' * 64, 'c' * 64, SHA
                    responses[base + '/review'] = dict(reportDigest=report, evidence=dict(
                        run=run, taskRevision='revision-1', diffDigest=diff, baseRevisions={'repo': 'base-commit'}))
                    responses[base + '/publication'] = dict(digest=digest, manifest=dict(
                        workspace=UUID, task=task, run=run, taskRevision='revision-1', diffDigest=diff,
                        reportDigest=report, git=dict(repositoryKey='repo', baseCommit='base-commit')))
                    write = f'{base}/publication/{digest}/approve'
                    answer, prompt = digest, 'type its full digest'
                    reviewed = [dict(version=1, status='ok', httpStatus=200, data=data) for data in responses.values()]
                elif topic == ['run', 'apply-intent']:
                    _, _, operation, digest = command
                    self.assertEqual(digest, SHA.upper())
                    write = f'{root}/engineering/intents/{operation}/candidate/{digest}/apply'
                    answer, prompt = digest, 'complete candidate digest'
                    reviewed = []
                else:
                    _, _, task, filename = command
                    self.assertEqual(filename, 'outcome.json')
                    base = f'{root}/reports/tasks/{task}'
                    metadata = dict(task=task, revision=0)
                    responses[base] = metadata
                    body = dict(operation=UUID, expectedRevision=0, run=THIRD, candidateDigest=SHA,
                                reportDigest=None, disposition='Accepted', supersedes=None, materialRework=False)
                    (workspace / filename).write_text(json.dumps(body))
                    write = base + '/outcomes'
                    answer, prompt = 'Accepted', 'Type Accepted; this does not approve publication'
                    reviewed = [dict(version=1, status='ok', httpStatus=200, data=metadata),
                                dict(version=1, status='outcome-review', httpStatus=0, data=body)]

                # Pass the displayed line verbatim to the real session loop.
                # Do not reconstruct it with shell quoting or continuation rules.
                for local in (False, True):
                    with self.subTest(topic=topic, local=local, displayed_example=True):
                        session_result = probe(localSession=local, sessionLines=[displayed_line, answer, 'logout'],
                                               interactiveResponses=responses)
                        self.assertEqual(session_result['exit'], 0)
                        self.assertFalse(session_result['signedIn'])
                        self.assertIn(prompt, session_result['diagnostic'])
                        self.assertEqual(session_result['diagnostic'].count('confluxor> '), 2)
                        self.assertNotIn('Usage:', session_result['stdout'] + session_result['diagnostic'])
                        self.assertTrue(session_result['stdout'].endswith('STATUS\tok\nHTTP\t200\nSTATUS\tsigned-out\nHTTP\t0\n'))
                        self.assertEqual([(req['method'], req['target']) for req in session_result['requests']],
                                         [('GET', path) for path in responses] + [('POST', write)])

                vectors = [command, [*command, '--poll', '1'], [*command, '--poll', '2']]
                for confirmed in (True, False):
                    # A wrong case is a real decline: none of the confirmation
                    # values may be accepted case-insensitively.
                    results = probe(topics=[], vectors=vectors, interactiveResponses=responses,
                                    interactiveAnswer=answer.swapcase() if not confirmed else answer)['vectors']
                    for index, observed in enumerate(results):
                        with self.subTest(topic=topic, confirmed=confirmed, command=vectors[index]):
                            wrote = confirmed and index != 2
                            expected = [('GET', path) for path in responses]
                            if wrote:
                                expected.append(('POST', write))
                            self.assertEqual([(req['method'], req['target']) for req in observed['requests']], expected)
                            confirmation, = observed['confirmations']
                            self.assertIn(prompt, confirmation['prompt'])
                            self.assertEqual(confirmation['requestCount'], len(responses))
                            self.assertEqual(confirmation['output'], reviewed)
                            for req in observed['requests']:
                                self.assertTrue(req['noStore'])
                                self.assertTrue(req['testAuthorization'])
                                if req['method'] == 'POST' and body is not None:
                                    self.assertEqual(req['contentType'], 'application/json')
                                    self.assertEqual(json.loads(req['body'], object_pairs_hook=unique_object), body)
                                else:
                                    self.assertIsNone(req['body'])
                            code, status, http = ((0, 'ok', 200) if wrote else
                                                  (2, 'invalid-poll', 400) if confirmed else
                                                  (4, 'approval-cancelled', 409))
                            self.assertEqual(observed['exit'], code)
                            self.assertEqual(observed['output'], [*reviewed, envelope(status, http)])

    def test_file_validation_precedes_write_poll_rejection(self):
        prompt = ('run', 'intent', UUID, OTHER, '1', 'Analyze', THIRD, 'prompt')
        answer = ('questions', 'answer', UUID)
        cases = [
            (prompt, 'prompt.txt', 'invalid-poll', 400),
            (prompt, 'missing-prompt.txt', 'unavailable-or-invalid-input', 503),
            (prompt, 'empty-prompt.txt', 'invalid-prompt', 400),
            (answer, 'answer.json', 'invalid-poll', 400),
            (answer, 'missing-answer.json', 'unavailable-or-invalid-input', 503),
            (answer, 'invalid-answer.json', 'unavailable-or-invalid-input', 503),
            (answer, 'malformed-answer.json', 'unavailable-or-invalid-input', 503),
        ]
        vectors = [[*prefix, name, '--poll', '2'] for prefix, name, _, _ in cases]
        with tempfile.TemporaryDirectory(prefix='confluxor-cli-file-poll-') as directory:
            probe = build_probe(Path(directory))
            payload = probe(topics=[], vectors=vectors)
            local_payload = probe(topics=[], vectors=vectors, localExecution=True)
        for args, (_, _, status, http), observed, local in zip(vectors, cases, payload['vectors'], local_payload['vectors'], strict=True):
            with self.subTest(args=args):
                self.assertIsNone(observed['check'])
                self.assertEqual(observed['helpExit'], 2)
                self.assertEqual(observed['helpOut'], '')
                self.assertIn('Usage:', observed['helpError'])
                self.assertEqual(observed['exit'], 2)
                self.assertEqual(observed['result'], envelope(status, http))
                self.assertEqual(observed['requests'], [])
                self.assertEqual(local['exit'], observed['exit'])
                self.assertEqual(local['stdout'], observed['stdout'])
                self.assertEqual(local['requests'], [])
                file_operand = 'PROMPT_FILE' if args[0] == 'run' else 'ANSWER_FILE'
                self.assertIn('Check ' + file_operand, observed['executionError'])
                self.assertIn('Check ' + file_operand, local['executionError'])
                self.assertIn('Usage:', observed['executionError'])
                self.assertIn('Usage:', local['executionError'])
                self.assertIn(' '.join(args[:2]), ' '.join(observed['executionError'].split()))
                # With closed stdin the real launcher must not try to validate
                # a file or synthesize the client's later poll error.
                result = invoke(*MANAGED, *args)
                self.assertNotEqual(result.returncode, 0, result)
                self.assertIn(b'Credential input unavailable', result.stdout + result.stderr)

    def check_request(self, args, observed):
        path = max((path for path in REQUESTS if list(args[:len(path.split())]) == path.split()), key=len)
        signature = REQUESTS[path]
        tail = list(args[len(path.split()):])
        options = {}
        # Only a recognized final poll pair is stripped. In a stop-policy
        # tail, --poll help must survive intact in the expected request body.
        if len(tail) >= 2 and tail[-2] == '--poll' and tail[-1] in {str(n) for n in range(1, 21)}:
            del tail[-2:]
        while len(tail) >= 2 and tail[-2] in ('--after', '--after-version', '--before', '--limit'):
            options[tail[-2]] = tail[-1]
            del tail[-2:]
        if path == 'logout':
            self.assertEqual(observed['exit'], 0)
            self.assertEqual(observed['result'], envelope('signed-out', 0))
            self.assertEqual(observed['requests'], [])
            return
        if signature.startswith('GATE '):
            self.assertEqual(observed['exit'], 5)
            self.assertEqual(observed['result'], envelope(signature[5:], 403))
            self.assertEqual(observed['requests'], [])
            return
        method, target = signature.split(' ', 1)
        if path == 'run history' and len(tail) == 2:
            target += '/{1}/history'
        if path in ('observe run', 'observe exception-history') and len(tail) == 3:
            target += '?after={2}'
        if path == 'task assign':
            if tail[2] == 'none':
                target = target.replace('&owner={2}', '')
            if len(tail) == 4:
                target += '&delegatePrincipal={3}'
        self.assertEqual(observed['exit'], 2)
        self.assertEqual(observed['result'], envelope('not-found-or-denied', 404))
        request, = observed['requests']
        self.assertEqual(request['method'], method.rstrip('+'))
        # The client adds pagination in reverse suffix order. Query order is not
        # a command contract, but parameter names and values are.
        from urllib.parse import parse_qsl, urlsplit
        target = target.replace('@', '/api/v1/').replace('~', '/api/v1/workspaces/' + UUID + '/')
        target = urlsplit(target.format(*tail))
        actual = urlsplit(request['target'])
        self.assertEqual(actual.path, target.path)
        names = {'--after': 'after', '--after-version': 'afterVersion', '--before': 'before', '--limit': 'limit'}
        self.assertCountEqual(parse_qsl(actual.query), parse_qsl(target.query) +
                              [(names[key], value) for key, value in options.items() if key in names])
        self.assertTrue(request['noStore'])
        self.assertTrue(request['testAuthorization'])
        if method.endswith('+'):
            self.assertEqual(request['contentType'], 'application/json')
            body = json.loads(request['body'], object_pairs_hook=unique_object)
            expected = expected_body(path, tail)
            if expected is None:
                # For encoders without a separate wire fixture, verify that the
                # client forwards the exact direct encoder result for these operands.
                expected = observed['encoderBody']
                self.assertIsInstance(expected, dict)
            # Comparing canonical JSON also distinguishes true from 1 and 1.0
            # from 1 (plain Python dict equality would not).
            self.assertEqual(json.dumps(body, sort_keys=True), json.dumps(expected, sort_keys=True))
        else:
            self.assertIsNone(request['body'])


def unique_object(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise AssertionError(f'Duplicate JSON fields: {pairs!r}')
    return result


def expected_body(path, tail):
    def stop_controls(admission, dispatch, publication, *disabled):
        return dict(proposed=dict(admissionEnabled=admission == 'enabled', dispatchEnabled=dispatch == 'enabled',
                                  publicationEnabled=publication == 'enabled', disabledProviders=list(disabled)))

    if path.startswith('platform allocation '):
        action = path.split()[-1]
        operation, version, *operands = tail
        if action == 'create':
            to, amount = operands
            details = {'to': to, 'amount': amount}
        elif action == 'transfer':
            source, to, amount = operands
            details = {'from': source, 'to': to, 'amount': amount}
        else:
            assert action == 'reverse'
            source_version, = operands
            details = {'sourceVersion': int(source_version)}
        return dict(version=1, action=action, operation=operation, expectedVersion=int(version), **details)
    if path == 'platform ceiling':
        operation, account, revision, amount = tail
        return dict(version=1, operation=operation, account=account, expectedVersion=int(revision), ceiling=amount)
    if path == 'platform plan':
        revision, *controls = tail
        return dict(version=1, expectedRevision=revision, **stop_controls(*controls))
    if path in ('platform stage', 'platform activate', 'platform rollback'):
        operation, revision, base, *rest = tail
        proposal = stop_controls(*rest) if path == 'platform stage' else dict(proposed=None)
        return dict(version=1, operation=operation, expectedVersion=int(revision), expectedBase=base,
                    sourceVersion=0 if path == 'platform stage' else int(rest[0]), **proposal)
    if path in ('platform maintenance begin', 'platform maintenance end'):
        operation, epoch = tail
        return dict(version=1, operation=operation, expectedEpoch=int(epoch), enabled=path.endswith(' begin'))
    if path.startswith('platform provider-registration '):
        operation, revision, inventory, base, provider, action, target, *receipt = tail
        return dict(version=1, operation=operation, expectedVersion=int(revision), expectedInventory=inventory,
                    expectedBase=base, provider=provider, action=action, target=target,
                    declaration=receipt[0] if receipt else None, sourceVersion=int(receipt[1]) if receipt else None)
    if path in ('platform provider-config plan', 'platform provider-config stage'):
        staged = path.endswith(' stage')
        revision, inventory, target = tail[1:4] if staged else tail
        result = dict(version=1, expectedVersion=int(revision), expectedInventory=inventory, generation=target)
        if staged:
            result.update(operation=tail[0], planDigest=tail[4])
        return result
    if path.rsplit(' ', 1)[0] in ('platform engineering', 'platform telemetry-profile', 'platform provider-config') and path.split()[-1] in ('stage', 'activate', 'rollback'):
        operation, revision, inventory, target = tail
        staged = path.endswith(' stage')
        return dict(version=1, operation=operation, expectedVersion=int(revision), expectedInventory=inventory,
                    sourceVersion=0 if staged else int(target), generation=target if staged else None)
    if path == 'bootstrap personal-workspace':
        operation, owner, display = tail
        return dict(operation=operation, expectedRevision=0, expectedOwner=owner, displayName=display)
    if path == 'platform create-workspace':
        operation, grant, display = tail
        return dict(version=1, operation=operation, action='create', expectedRevision=0,
                    expectedGrantRevision=grant, displayName=display)
    if path == 'platform billing-reconcile':
        workspace, job, receipt, revision = tail
        return dict(version=1, operation=receipt, workspace=workspace, job=job, receipt=receipt,
                    expectedVersion=int(revision), reason='terminal-receipt')
    if path in ('platform validate-credential', 'platform verify-credential-custody'):
        operation, _, revision, receipt = tail
        return dict(operation=operation, expectedVersion=revision, expectedReceipt=receipt,
                    action='validate-custody' if path.endswith('custody') else 'validate-selection')
    if path == 'project create':
        visibility, name, operation = tail
        return dict(visibility=visibility, name=name, operation=operation)
    if path == 'project set-member':
        _, principal, action, revision, operation = tail
        return dict(principal=principal, operation=operation, expectedRevision=int(revision), active=action == 'grant')
    if path == 'project save-profile':
        _, profile, revision, name, policy, operation = tail
        result = dict(operation=operation, expectedRevision=int(revision), name=name, policy=policy)
        if profile != 'new':
            result['profile'] = profile
        return result
    if path == 'run intent':
        project, profile, revision, mode, operation, source, *values = tail
        result = dict(project=project, profile=profile, profileRevision=int(revision), mode=mode, operation=operation)
        if source == 'prompt':
            result['prompt'] = 'Offline parity fixture'
        else:
            result['importedTask'], result['expectedTaskRevision'], *successor = values
            if successor:
                flag, result['supersedes'] = successor
                assert flag == '--supersedes' and mode == 'Build'
        return result
    if path == 'questions answer':
        return dict(scope={'workspace': UUID}, version=1, values={'example': 'offline'})
    if path in ENCODER_ADAPTER_FORMS:
        return None
    raise AssertionError(f'Missing request payload expectation: {path}')


ENCODER_ADAPTER_FORMS = {
    *(f'platform {family} {action}' for family in ('routing', 'execution') for action in ('declare', 'activate')),
    'platform provider-config input-limits set', 'workspace provider-input-limits',
    'workspace restrict-providers', 'workspace restrict-routing', 'workspace rename',
    'workspace change-provider-delegation', 'workspace set-governance-delegation',
}


SHA = 'a' * 64
THIRD = '33333333-3333-4333-8333-333333333333'
GOV = ('workspace', 'set-governance-delegation', UUID, OTHER, THIRD, '0', SHA, '1', SHA, 'withdrawn')
ALLOW = ('workspace', 'allowance', OTHER, 'MeteredMonetary', '1', '0')
STOP_LITERAL = [
    ('platform', 'plan', SHA, 'enabled', 'disabled', 'disabled', '--bogus'),
    ('platform', 'stage', UUID, '0', SHA, 'enabled', 'disabled', 'disabled', '--bogus'),
]
STOP_POLL_LITERAL = [(*args[:-1], '--poll', 'help') for args in STOP_LITERAL]
STOP_DUPLICATES = [
    (*args[:-1], marker, marker)
    for args in STOP_LITERAL for marker in ('--help', '-h', 'help')
]
PARSER_ERRORS = [
    ((*ALLOW[:2], 'bad-id', *ALLOW[3:]), 'invalid-command', 400, 2),
    ((*ALLOW[:3], 'bad-funding', *ALLOW[4:]), 'invalid-command', 400, 2),
    ((*ALLOW[:-1], '2'), 'unavailable-or-invalid-input', 503, 2),
    ((*GOV[:2], 'bad-id', *GOV[3:]), 'invalid-command', 400, 2),
    ((*GOV[:3], 'bad-id', *GOV[4:]), 'invalid-command', 400, 2),
    ((*GOV[:7], '1025', *GOV[8:]), 'unavailable-or-invalid-input', 503, 2),
    ((*GOV, '2027-01-01T00:00:00Z'), 'unavailable-or-invalid-input', 503, 2),
    (('project', 'list', 'extra', '--limit', '1'), 'invalid-pagination', 400, 2),
    (('project', 'members', '--limit', '1'), 'invalid-pagination', 400, 2),
    (('project', 'members', 'bad-id', '--limit', '1'), 'invalid-command', 400, 2),
    (('run', 'history', UUID, '--after-version', '0'), 'invalid-pagination', 400, 2),
    (('run', 'history', UUID, OTHER, '--after', UUID), 'invalid-pagination', 400, 2),
    (('workspace', 'list', '--limit', '1', '--limit', '2'), 'invalid-pagination', 400, 2),
    (('platform', 'governance', '--before', '2', '--before', '1'), 'invalid-pagination', 400, 2),
    (('platform', 'governance', '--limit', '1'), 'invalid-pagination', 400, 2),
    (('workspace', 'list', '--poll', '2', '--limit', '1'), 'invalid-pagination', 400, 2),
    (('task', 'list', '--limit', '1', '--poll', '21'), 'invalid-command', 400, 2),
    (('run', 'cancel', UUID, OTHER, '--poll', '2'), 'invalid-poll', 400, 2),
]
ACCEPTED_VARIANTS = [
    *STOP_POLL_LITERAL,
    *((*args, '--poll', '1') for args in STOP_POLL_LITERAL),
    ('workspace', 'list', '--after', UUID, '--limit', '100', '--poll', '20'),
    ('observe', 'run-governance', UUID, OTHER, '--limit', '25'),
    ('observe', 'run', UUID, OTHER, '0'),
    ('run', 'history', UUID, OTHER, '--after-version', '0', '--limit', '100'),
    ('platform', 'governance', '--before', '1'),
    ('platform', 'governance-decisions', '--before', '9223372036854775807'),
    ('source', 'status', UUID, 'help'),
    ('source', 'status', UUID, '--json'),
    ('project', 'create', 'shared', 'A shared project', UUID),
    ('project', 'set-member', UUID, OTHER, 'revoke', '1', THIRD),
    ('project', 'save-profile', UUID, OTHER, '1', 'Profile', THIRD, UUID),
    ('run', 'intent', UUID, OTHER, '1', 'Build', THIRD, 'task', UUID, 'revision-2'),
    ('run', 'intent', UUID, OTHER, '1', 'Analyze', THIRD, 'prompt', '--help'),
    ('run', 'intent', UUID, OTHER, '1', 'Build', THIRD, 'task', UUID, 'revision-2', '--supersedes', OTHER),
    ('task', 'assign', UUID, '3:0', OTHER, THIRD),
    ('task', 'assign', UUID, '3:0', 'none'),
    ('platform', 'maintenance', 'end', UUID, '0'),
    ('workspace', 'restrict-routing', UUID, '0', SHA, '1', 'example-provider', 'Subscription', SHA),
    ('workspace', 'provider-input-limits', UUID, '0', SHA, 'example-provider', 'example-provider', '1', '65536'),
    ('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'active', '2027-01-01T00:00:00.123456Z'),
    (*GOV[:-1], 'active', '2027-01-01T00:00:00Z'),
    (*ALLOW[:3], 'PrepaidMonetaryCredit', '1000000000000', '0'),
    *(('platform', 'provider-registration', 'declare', UUID, '0', SHA, OTHER, 'example-provider', action, THIRD)
      for action in ('disable', 're-enable')),
    ('platform', 'provider-registration', 'activate', UUID, '17', 'b' * 64, OTHER, 'vendor/model', 'disable', THIRD,
     '44444444-4444-4444-8444-444444444444', '23'),
    ('platform', 'provider-config', 'stage', UUID, '17', 'b' * 64, THIRD, 'c' * 64),
    ('platform', 'stage', UUID, '17', 'b' * 64, 'enabled', 'disabled', 'enabled', 'provider-one', 'provider-two'),
    ('platform', 'ceiling', UUID, OTHER, '17', '100.250000'),
    ('workspace', 'provider-input-limits', UUID, '17', 'b' * 64, 'demo,other', 'demo', '1', '65536', 'other', '42', '99'),
    ('workspace', 'restrict-providers', UUID, '17', 'b' * 64, 'demo', 'other'),
]
ENCODER_ERRORS = [
    (('platform', 'allocation', kind, *tail), 'unavailable-or-invalid-input', 503)
    for kind in ('metered', 'prepaid')
    for tail in [('create', UUID, '0', OTHER, '0'), ('transfer', UUID, '0', OTHER, OTHER, '1'),
                 ('reverse', UUID, '0', '0'), ('unknown', UUID, '0')]
] + [
    (tuple('bad!' if word == '--bogus' else word for word in args), 'unavailable-or-invalid-input', 503)
    for args in STOP_LITERAL
] + [
    (('platform', 'provider-config', 'input-limits', 'set', UUID, '0', 'example-provider', '0', '65536'), 'unavailable-or-invalid-input', 503),
    (('platform', 'provider-config', 'input-limits', 'set', UUID, '0', 'example-provider', '1', '262145'), 'unavailable-or-invalid-input', 503),
    (('workspace', 'restrict-routing', UUID, '0', SHA, '2', '-', '-', SHA), 'unavailable-or-invalid-input', 503),
    (('workspace', 'restrict-routing', UUID, '0', SHA, '0', '-', '-', SHA, SHA), 'unavailable-or-invalid-input', 503),
    (('workspace', 'restrict-routing', UUID, '0', SHA, '0', 'example-provider,example-provider', '-'), 'unavailable-or-invalid-input', 503),
    (('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'active', '2027-01-01T00:00:00.1234567Z'), 'unavailable-or-invalid-input', 503),
    ((*GOV[:-1], 'active'), 'unavailable-or-invalid-input', 503),
    (('platform', 'execution', 'declare', UUID, '0', SHA, OTHER, OTHER), 'unavailable-or-invalid-input', 503),
    (('platform', 'routing', 'activate', UUID, '0', SHA, OTHER, THIRD, UUID, '1'), 'unavailable-or-invalid-input', 503),
    (('platform', 'routing', 'activate', UUID, '0', SHA, OTHER, THIRD, OTHER, '0'), 'unavailable-or-invalid-input', 503),
    (('run', 'intent', UUID, OTHER, '0', 'Analyze', THIRD, 'task', UUID, 'rev-1'), 'invalid-command', 400),
    (('report', 'self', '2026-12-15'), 'invalid-command', 400),
]


def operand_boundaries():
    """Independent contract vectors, each paired with an adjacent invalid input."""
    maximum = 2**63 - 1
    nil = '00000000-0000-0000-0000-000000000000'
    cursor = UUID.replace('-', '')
    withdraw = ('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'withdrawn')
    route = ('workspace', 'restrict-routing', UUID, '0', SHA, '0', '-', '-')
    model_refs = tuple(f'{i:064x}' for i in range(64))
    pairs = [
        (('task', 'show'), UUID, [nil, cursor]),
        (('project', 'create', 'personal'), 'x' * 120, ['x' * 121, '', ' x', 'x ', 'x\t'], (UUID,)),
        (('project', 'create'), 'shared', ['Shared', 'private'], ('Example', UUID)),
        (('bootstrap', 'personal-workspace', UUID, OTHER), 'x' * 128, ['x' * 129, '']),
        (('project', 'set-member', UUID, OTHER), 'revoke', ['remove'], ('0', THIRD)),
        (('project', 'set-member', UUID, OTHER, 'grant'), str(maximum - 1), [str(maximum), '-1'], (THIRD,)),
        (('project', 'save-profile', UUID), 'new', [OTHER], ('0', 'Example', THIRD, UUID)),
        (('run', 'intent', UUID, OTHER), str(maximum - 1), ['0', str(maximum)], ('Assist', THIRD, 'task', UUID, 'r')),
        (('run', 'intent', UUID, OTHER, '1'), 'Build', ['build'], (THIRD, 'task', UUID, 'r')),
        (('run', 'intent', UUID, OTHER, '1', 'Analyze', THIRD, 'task', UUID), 'r' * 256, ['r' * 257, '', 'r\n']),
        (('run', 'intent', UUID, OTHER, '1', 'Build', THIRD, 'task', UUID, 'r', '--supersedes'), OTHER, [nil, 'bad-id']),
        (('run', 'intent', UUID, OTHER, '1'), 'Build', ['Analyze', 'Assist'],
         (THIRD, 'task', UUID, 'r', '--supersedes', OTHER)),
        (('task', 'assign', UUID), f'{maximum - 1}:0', ['1', '1:2:3', '-1:0', ':1', f'{maximum}:0'], (OTHER,)),
        (('task', 'assign', UUID, '1:0'), OTHER, [nil, 'None', '']),
        (('task', 'assign', UUID, '1:0', OTHER), THIRD, [OTHER, nil, 'none']),
        (('task', 'assign', UUID, '1:0'), OTHER, ['none'], (THIRD,)),
        (('platform', 'maintenance', 'begin', UUID), str(maximum), [str(maximum + 1), '-1', '+1', '１']),
        (('platform', 'maintenance', 'end'), UUID, [nil], ('1',)),
        (('source', 'status', UUID), 's' * 256, ['s' * 257, '', 's\t']),
        (('platform', 'models'), 'p' * 80, ['p' * 81, 'a/b', '-p']),
        (('platform', 'model-qualification'), 'p:/' + 'x' * 125, ['p:/' + 'x' * 126, 'p?x', '-p']),
        (('platform', 'credential'), SHA, [SHA.upper(), SHA[:-1], 'g' + SHA[1:]]),
        (('candidate', 'publish', UUID, OTHER), SHA.upper(), [SHA[:-1], 'g' + SHA[1:]]),
        (('observe', 'execution', '2026-12-14'), '2027-01-14', ['2027-01-15', '2026-12-14', '2026-12-9']),
        (('usage', '2026-12-14T00:00:00Z'), '2026-12-15T00:00:00Z', ['2026-12-15T00:00:00+00:01', 'not-a-date']),
        (('report', 'self'), '2026-12-14', ['2026-12-15', '2026-12-7']),
        (('observe', 'policy', UUID), '1024', ['1025', '-1']),
        (('workspace', 'governance-evidence', UUID), '1', ['0', '1025']),
        (('observe', 'run', UUID, OTHER), str(maximum), [str(maximum + 1), '-1']),
        (('observe', 'exception-history', UUID, OTHER), f'{"9" * 19}.1.{cursor}.0',
         [f'{"9" * 20}.1.{cursor}.0', f'0.2.{cursor}.0', f'0.1.{UUID}.0', f'0.1.{cursor}.-1']),
        (('recovery', 'resolve', UUID, OTHER), str(maximum), ['0', str(maximum + 1)]),
        (('platform', 'stage', UUID), str(maximum), [str(maximum + 1), '+1', '-1', '１'],
         (SHA, 'enabled', 'disabled', 'disabled'), 'unavailable-or-invalid-input'),
        (('platform', 'activate', UUID, '0', SHA), str(maximum), [str(maximum + 1), '+1', '-1', '１'],
         (), 'unavailable-or-invalid-input'),
        (('observe', 'ack', UUID), str(maximum), [str(maximum + 1), '+1', '-1', '１']),
        (('workspace', 'list', '--after'), UUID, [nil, cursor], (), 'invalid-pagination'),
        (('workspace', 'list', '--limit'), '1', ['0', '101'], (), 'invalid-pagination'),
        (('observe', 'run-governance', UUID, OTHER, '--limit'), '25', ['26'], (), 'invalid-pagination'),
        (('run', 'history', UUID, OTHER, '--after-version'), str(maximum), ['-1', str(maximum + 1)], (), 'invalid-pagination'),
        (('platform', 'governance-decisions', '--before'), '1', ['0', str(maximum + 1)], (), 'invalid-pagination'),
        (('task', 'list', '--poll'), '1', ['0', '21']),
        (('platform', 'provider-config', 'input-limits', 'set', UUID, '0', 'demo', '262144'),
         '262144', ['0', '262145'], (), 'unavailable-or-invalid-input'),
        (('workspace', 'change-provider-delegation', UUID, OTHER, '0', SHA, 'active'),
         '2027-01-01T00:00:00.123456Z', ['2027-01-01T00:00:00.1234567Z', '2027-01-01T00:00:00+00:00'],
         (), 'unavailable-or-invalid-input'),
        (('workspace', 'change-provider-delegation', UUID, OTHER), '0', ['-1'],
         (SHA, 'withdrawn'), 'unavailable-or-invalid-input'),
        ((*route[:5],), '1', ['2'], ('-', '-'), 'unavailable-or-invalid-input'),
    ]
    bad_usd = ('.5', '1.', '01', '+1', '-1', '１', '1e0', '1.0000001')
    for prefix, suffix in [
        (('platform', 'ceiling', UUID, OTHER, '0'), ()),
        (('platform', 'allocation', 'metered', 'create', UUID, '0', OTHER), ()),
        (('platform', 'allocation', 'prepaid', 'transfer', UUID, '0', OTHER, THIRD), ()),
        (ALLOW[:-2], ('0',)),
        (ALLOW[:-1], ()),
    ]:
        pairs.append((prefix, '0.500000', bad_usd, suffix, 'unavailable-or-invalid-input'))
    yield ('platform', 'ceiling', UUID, OTHER, '0', '0'), None, None
    yield (*ALLOW[:-2], '0', '0'), None, None
    for prefix, valid, invalid, *extras in pairs:
        suffix = extras[0] if extras else ()
        status = extras[1] if len(extras) > 1 else 'invalid-command'
        yield (*prefix, valid, *suffix), None, None
        for value in invalid:
            yield (*prefix, value, *suffix), status, 503 if status == 'unavailable-or-invalid-input' else 400

    rejected = ('unavailable-or-invalid-input', 503)
    receipt = '44444444-4444-4444-8444-444444444444'
    for family in ('provider-registration', 'routing', 'execution'):
        extra = ('vendor/model', 'disable') if family == 'provider-registration' else ()
        operands = (UUID, '0', SHA, OTHER, *extra)
        declare = ('platform', family, 'declare', *operands)
        activate = ('platform', family, 'activate', *operands)
        yield (*declare, THIRD), None, None
        yield (*declare, OTHER), *rejected
        yield (*activate, THIRD, receipt, '1'), None, None
        yield (*activate, OTHER, receipt, '1'), *rejected
        yield (*activate, THIRD, UUID, '1'), *rejected
        yield (*activate, THIRD, receipt, '0'), *rejected

    short_ids = tuple(f'p{i}' for i in range(129))
    long_ids = tuple(f'p{i:03d}'.ljust(128, 'x') for i in range(31))
    last = 'z' * 97
    assert len(','.join((*long_ids, last))) == 4096
    for prefix in (('platform', 'plan', SHA), ('platform', 'stage', UUID, '0', SHA)):
        # The probe validates full help and compares each accepted request's
        # three JSON booleans to the independently expected switch values.
        for switches in product(('enabled', 'disabled'), repeat=3):
            yield (*prefix, *switches), None, None
        for slot in range(3):
            switches = ['enabled', 'enabled', 'enabled']
            switches[slot] = 'bogus'
            yield (*prefix, *switches), *rejected
        command = (*prefix, 'enabled', 'disabled', 'disabled')
        yield (*command, 'vendor:catalog/model'), None, None
        yield (*command, *short_ids[:128]), None, None
        yield (*command, *short_ids), *rejected
        yield (*command, *long_ids, last), None, None
        yield (*command, *long_ids, last + 'z'), *rejected

    providers = tuple(f'p{i}' for i in range(65))
    restrict = ('workspace', 'restrict-providers', UUID, '0', SHA)
    limits = ('workspace', 'provider-input-limits', UUID, '0', SHA)
    effective = ','.join(providers[:64])
    triples = tuple(value for provider in providers[:64] for value in (provider, '1', '786432'))
    yield restrict, None, None
    yield (*restrict, *providers[:64]), None, None
    yield (*restrict, *providers), 'unavailable-or-invalid-input', 503
    yield (*restrict, providers[0], providers[0]), 'unavailable-or-invalid-input', 503
    yield (*limits, '-'), None, None
    yield (*limits, effective, *triples), None, None
    yield (*limits, effective, *triples, providers[64], '1', '786432'), 'unavailable-or-invalid-input', 503
    yield (*limits, effective, providers[0], '1', '786433'), 'unavailable-or-invalid-input', 503
    yield (*limits, effective, providers[0], '1', '65536', providers[0], '2', '65536'), 'unavailable-or-invalid-input', 503

    yield (*route, *model_refs), None, None
    yield (*route, *model_refs, f'{64:064x}'), 'unavailable-or-invalid-input', 503
    yield (*route, *model_refs, model_refs[0]), 'unavailable-or-invalid-input', 503
    yield (*withdraw, '2027-01-01T00:00:00Z'), 'unavailable-or-invalid-input', 503
    yield ('project', 'list', '--after', UUID, '--limit', '100', '--poll', '20'), None, None
    yield ('project', 'list', '--poll', '20', '--after', UUID), 'invalid-pagination', 400
    yield ('project', '--after', UUID, 'list'), 'invalid-command', 400
    yield ('run', 'cancel', UUID, OTHER, '--poll', '1'), None, None
    yield ('run', 'cancel', UUID, OTHER, '--poll', '2'), 'invalid-poll', 400
    for ledger in ('metered', 'prepaid'):
        allocation = ('platform', 'allocation', ledger)
        yield (*allocation, 'create', UUID, str(maximum - 1), OTHER, '0.000001'), None, None
        yield (*allocation, 'create', UUID, str(maximum - 1), OTHER, '0.0000001'), 'unavailable-or-invalid-input', 503
        yield (*allocation, 'create', UUID, str(maximum), OTHER, '0.000001'), 'unavailable-or-invalid-input', 503
        yield (*allocation, 'transfer', UUID, '0', OTHER, THIRD, '1000000000000000000000000'), None, None
        yield (*allocation, 'transfer', UUID, '0', OTHER, THIRD, '1000000000000000000000001'), 'unavailable-or-invalid-input', 503
        yield (*allocation, 'transfer', UUID, '0', OTHER, OTHER, '1'), 'unavailable-or-invalid-input', 503
        yield (*allocation, 'reverse', UUID, '0', '1'), None, None
        yield (*allocation, 'reverse', UUID, '0', '0'), 'unavailable-or-invalid-input', 503


def envelope(status, http):
    return dict(version=1, status=status, httpStatus=http, data=None)


def expand(pattern):
    alternative = re.search(r'\{([a-z,-]+)\}', pattern)
    if alternative is None:
        yield pattern
    else:
        for word in alternative[1].split(','):
            yield from expand(pattern[:alternative.start()] + word + pattern[alternative.end():])


def catalog_rows(catalog):
    for raw, kind, parameters in re.findall(r'^ *([a-z][a-z {},-]*)\|([A-Z])\|[^|\n]*\|([^|\n]*)\|', catalog, re.M):
        for path in expand(raw):
            yield path, kind, parameters


def list_shapes(pattern, guard=''):
    """Normalize C# list-pattern fields, retaining every literal and its position."""
    fields = []
    for field in map(str.strip, pattern.split(',')):
        choices = re.findall(r'"([A-Za-z0-9-]+)"', field)
        capture = re.fullmatch(r'var (\w+)', field)
        if not choices and capture:
            selector = re.search(r'\b' + capture[1] + r'\s+is\s+("[A-Za-z0-9-]+"(?:\s+or\s+"[A-Za-z0-9-]+")*)', guard)
            if selector:
                choices = re.findall(r'"([A-Za-z0-9-]+)"', selector[1])
        if not choices:
            if re.fullmatch(r'\.\.(?:\s+var \w+)?', field):
                choices = ['*']
            elif capture or field == '_':
                choices = ['_']
            else:
                raise AssertionError(f'Unrecognized client route field: {field!r}')
        fields.append(choices)
    return product(*fields)


def help_syntax_shapes(text, label):
    syntaxes = re.findall(rf'^{re.escape(label)}: confluxor ([^\n]+(?:\n  [^\n]+)*)', text, re.M)
    assert syntaxes, (label, text)
    routes = set()
    for syntax in syntaxes:
        # COMMAND ... is the required opaque tail of a one-shot form. Expand
        # each synopsis separately so shell and one-shot flags never mix.
        words = ' '.join(syntax.split()).replace('COMMAND ...', '*')
        fields = []
        for token in re.findall(r'\[[^\]]+\]|[^\s\[\]]+', words):
            optional = token.startswith('[')
            parts = token[1:-1].split() if optional else [token]
            choices = [tuple('_' if word.isupper() else word for word in row)
                       for row in product(*(word.split('|') for word in parts))]
            fields.append([(), *choices] if optional else choices)
        routes.update(tuple(word for segment in shape for word in segment) for shape in product(*fields))
    return routes


def command_launcher_shapes(program):
    """Inventory the ordered prefixes consumed by the local and managed dispatchers.

    This source check recognizes the actual consuming patterns and index guards;
    the exact-binary matrix separately checks their runtime acceptance and order.
    """
    main, local = program.split('static async Task<int> RunLocalAccountAsync(', 1)
    local = local.split('var diagnosticArgs = args;', 1)[0]
    local_entry, = re.findall(r'if \(args is \[([^\]\n]+), \.\. var local\]\) return await RunLocalAccountAsync', main)
    ca_pattern, = re.findall(r'if \(args is \["--loopback-ca", var \w+, ([^\]]+), \.\.\]\)', main)
    ca_targets = {target for target, in list_shapes(ca_pattern)}

    local_flags = [(m.start(), [(), *list_shapes(m[1])]) for m in re.finditer(
        r'if \(args is \[([^\]\n]+), \.\. var (\w+)\]\)\s*\{[^{}]*\bargs = \2;', local)]
    local_json, = re.finditer(r'var json = args is \[([^\]\n]+), \.\.\];\s*if \(json\) args = args\[1\.\.\];', local)
    local_flags.append((local_json.start(), [(), *list_shapes(local_json[1])]))
    assert 'if (json && args.Length == 0)' in program
    local_routes = {prefix + tuple(word for part in flags for word in part) + ('*',)
                    for prefix in list_shapes(local_entry)
                    for flags in product(*(choices for _, choices in sorted(local_flags)))}
    local_routes |= {route[:-1] for route in local_routes if '--json' not in route}

    origin, = re.findall(r'if \(args is not \[([^\]\n]+), \.\.\]\)', main)
    scoped, = re.findall(r'var scoped = args is \[([^\]\n]+), \.\.\];', main)
    scoped_index, unscoped_index = map(int, re.search(r'var tokenIndex = scoped \? (\d+) : (\d+);', main).groups())
    token, = re.findall(r'if \(args.Length <= tokenIndex \|\| args\[tokenIndex\] != "([^"]+)"\)', main)
    json_flag, = re.findall(r'json = args.Length > commandIndex && args\[commandIndex\] == "([^"]+)";', main)
    assert 'var commandIndex = tokenIndex + 1;' in main
    assert 'var commandArgs = args[(commandIndex + (json ? 1 : 0))..];' in main
    assert 'commandArgs.Length == 0 || !Console.IsInputRedirected' in main
    managed_routes = set()
    for prefix, index in [(shape, unscoped_index) for shape in list_shapes(origin)] + [
            (shape, scoped_index) for shape in list_shapes(scoped)]:
        assert len(prefix) == index, (prefix, index)
        cas = [(), ('--loopback-ca', '_')] if prefix[0] in ca_targets else [()]
        for ca, json_option in product(cas, [(), (json_flag,)]):
            managed_routes.add(ca + prefix + (token,) + json_option + ('*',))
    return {'local': local_routes, '--origin': managed_routes}


def launcher_shapes(program):
    """Extract named launcher forms, separate from local/managed command routing."""
    launch = program.split('static async Task<int> MainAsync(', 1)[1].split(
        'if (args is not ["--origin", _, ..])', 1)[0]
    ca, = re.findall(r'if \(args is \["--loopback-ca", var \w+, ([^\]]+), \.\.\]\)', launch)
    ca_targets = {name for name, in list_shapes(ca)}
    branches = list(re.finditer(r'^( {8}| {12})if \(args is \[([^\]\n]+)\]', launch, re.M))
    routes, gated, nested = set(), set(), set()
    for index, branch in enumerate(branches):
        pattern = branch[2]
        if pattern.startswith(('"local",', '"--loopback-ca",')):
            continue
        indent = len(branch[1])
        if indent == 8 and pattern.endswith(', ..'):
            gated.update(name for name, _ in list_shapes(pattern))
            continue
        end = branches[index + 1].start() if index + 1 < len(branches) else len(launch)
        body = launch[branch.end():end]
        tail = re.search(r', \.\. var (\w+)$', pattern)
        tails = [()]
        if tail:
            pattern = pattern[:tail.start()]
            forms = re.search(r'\b' + tail[1] + r' is (?:not )?\((\[[^\]]*\](?:\s+or\s+\[[^\]]*\])*)\)', body)
            assert forms is not None, f'Unrecognized launcher tail: {branch[2]}'
            tails = [shape for fields in re.findall(r'\[([^\]]*)\]', forms[1])
                     for shape in (list_shapes(fields) if fields else [()])]
        for positional in list_shapes(pattern):
            name = positional[0]
            if indent == 12:
                nested.add(name)
            requires_ca = 'if (loopbackCa is null ||' in body
            if requires_ca:
                assert name in ca_targets, f'Missing CA prefix for {name}'
            for tail_shape in tails:
                if not requires_ca:
                    routes.add(positional + tail_shape)
                if name in ca_targets:
                    routes.add(('--loopback-ca', '_') + positional + tail_shape)
    assert gated == nested, f'Launcher dispatch gate differs from its routes: {gated ^ nested}'
    assert ca_targets - {'--origin'} <= {route[2] for route in routes if route[0] == '--loopback-ca'}
    return routes


def prompt_control_shapes(source):
    # Prompt controls terminate in the active session loop before ExecuteAsync.
    loop = source.split('internal static async Task<int> RunSessionAsync(', 1)[1]
    before_dispatch = loop.split('await client.ExecuteAsync(', 1)[0]
    return set(re.findall(r'string\.Equals\(line\.Trim\(\), "([a-z-]+)", StringComparison\.OrdinalIgnoreCase\)',
                          before_dispatch))


def client_shapes(client, allocation, stop_policy):
    # The session routes precede the main switch. Only these early list
    # patterns route commands; the suffix and workspace checks are predicates.
    before, switch = client.split('switch (args)', 1)
    execute = before.split('public async Task<int> ExecuteAsync(', 1)[1]
    early = re.findall(r'\bif\s*\(args is \[([^\]]+)\]', execute)
    routes = {shape for pattern in early for shape in list_shapes(pattern)}
    declarations = re.findall(r'\bcase\s+\[([^\]]+)\]\s*([^:]*):', switch.split('default: return Emit("invalid-command"', 1)[0])
    intent_inputs = [shape for pattern in re.findall(r'\bintentInput is \[([^\]]+)\]', switch)
                     for shape in list_shapes(pattern)]
    # Encode consumes the operation and account version before switching on
    # (action, values). Compose that prefix with each action-specific tail.
    allocation_prefix, = re.findall(
        r'if \(args is not \[var action, ([^\]\n]+), \.\. var values\]', allocation)
    allocation_inputs = [shape for action, pattern in re.findall(r'case \("([a-z-]+)", \[([^\]]+)\]\)', allocation)
                         for shape in list_shapes(f'"{action}", {allocation_prefix}, {pattern}')]
    # These clients intentionally dispatch a broad slice to a nested parser.
    # Use the nested syntax, not the over-approximating outer slice.
    proposed, = re.findall(r'\[([^\]\n]+)\]\s*=> Validate\(admission, dispatch, publication, disabled\)', stop_policy)
    proposed_shapes = list(list_shapes(proposed))
    assert intent_inputs and allocation_inputs
    for pattern, guard in declarations:
        for shape in list_shapes(pattern, guard):
            if shape == ('run', 'intent', '_', '_', '_', 'Analyze', '_', '*') or (
                    shape[:2] == ('run', 'intent') and shape[2:5] == ('_', '_', '_') and
                    shape[5] in ('Assist', 'Build') and shape[6:] == ('_', '*')):
                routes.update(shape[:-1] + tail for tail in intent_inputs
                              if shape[5] == 'Build' or '--supersedes' not in tail)
            elif shape in (('platform', 'allocation', 'metered', '*'), ('platform', 'allocation', 'prepaid', '*')):
                routes.add(shape[:-1])
                routes.update(shape[:-1] + tail for tail in allocation_inputs)
            elif shape == ('platform', 'stage', '_', '_', '_', '*'):
                routes.update(shape[:-1] + tail for tail in proposed_shapes)
            elif shape == ('observe', 'exception-history', '_', '_', '*') and re.search(
                    r'continuation\.Length == 0\s*\|\|\s*continuation\.Length == 1\s*&&\s*ExceptionHistoryCursor\(continuation\[0\]\)', guard):
                routes.update((shape[:-1], (*shape[:-1], '_')))
            elif shape == ('task', 'assign', '_', '_', '_', '*') and re.search(
                    r'\bassignedDelegate\.Length <= 1\b', guard):
                routes.update((shape[:-1], (*shape[:-1], '_')))
            else:
                routes.add(shape)
    return routes


def example_blocks(text):
    backslash = chr(92)
    lines = iter(text.splitlines())
    for line in lines:
        if not line.startswith('Example ('):
            continue
        session = line.startswith('Example (session input;')
        # At narrow widths, the prose label itself can wrap.
        while not line.endswith(':'):
            line = next(lines)
        physical = []
        while True:
            line = next(lines)
            assert line.startswith('  ') and line.strip(), line
            physical.append(line)
            if not line.endswith(backslash):
                break
            assert not session and line.endswith(' ' + backslash), line
        if session:
            assert next(lines) == '', 'A session example must occupy exactly one input line'
        yield session, physical


def shell_examples(text, width):
    """Extract argv using the displayed example's actual input grammar."""
    examples = []
    backslash = chr(92)
    for session, physical in example_blocks(text):
        if session:
            examples.append([word for word in physical[0].split(' ') if word])
            continue
        for line in physical:
            longest = max(map(len, line.split()))
            assert len(line) <= max(width, longest + 4), (width, line)
        examples.append(shlex.split('\n'.join(physical).replace(backslash + '\n', '')))
    return examples


# Independent positional synopsis contract for the public client routes.
# Keep semantic names (not just arity) so same-type operands cannot swap, and
# retain literal selectors and brackets/ellipsis. Other routes take no operands.
LEAF_OPERANDS = {}
for row in '''
bootstrap personal-workspace|OPERATION OWNER DISPLAY_NAME
workspace|WORKSPACE
workspace provider-delegation|PRINCIPAL
workspace change-provider-delegation|OPERATION PRINCIPAL REVISION GRANT_SHA256 DISPOSITION [EXPIRES_UTC]
workspace restrict-routing|OPERATION REVISION INSTALLATION_SHA256 FALLBACKS PROVIDERS_CSV FUNDING_CSV [MODEL_REF...]
workspace governance-delegation|PRINCIPAL RULE
workspace set-governance-delegation|PRINCIPAL RULE OPERATION REVISION GRANT_SHA256 POLICY_VERSION POLICY_SHA256 DISPOSITION [EXPIRES_UTC]
workspace governance-evidence|RULE POLICY_VERSION
workspace provider-input-limits|OPERATION REVISION INSTALLATION_SHA256 PROVIDERS_CSV [PROVIDER WORDS BYTES]...
workspace restrict-providers|OPERATION REVISION INSTALLATION_SHA256 [PROVIDER...]
workspace allowance|ALLOCATION FUNDING LIMIT_USD OPENING_USD
workspace rename|OPERATION REVISION POLICY_SHA256 DISPLAY_NAME
project create|VISIBILITY NAME OPERATION
project {members,profiles}|PROJECT
project set-member|PROJECT PRINCIPAL MEMBER_ACTION PROJECT_REVISION OPERATION
project save-profile|PROJECT PROFILE_OR_NEW PROJECT_REVISION NAME POLICY OPERATION
task show|TASK
task assign|TASK BACKLOG_REVISION ASSIGNEE [DELEGATE]
source {status,sync,reconcile}|CONNECTION CONTAINER
run intent|PROJECT PROFILE PROFILE_REVISION MODE OPERATION prompt PROMPT_FILE
run intent|PROJECT PROFILE PROFILE_REVISION MODE OPERATION task TASK TASK_REVISION
run intent|PROJECT PROFILE PROFILE_REVISION Build OPERATION task TASK TASK_REVISION --supersedes PREDECESSOR_RUN
run capture-source|INTENT_OPERATION EXPECTED_RUN
run {execute-intent,review-intent,export-intent}|INTENT_OPERATION
run apply-intent|INTENT_OPERATION APPLY_DIGEST
run start|TASK NEW_RUN MODE
run {continue,cancel,show,output,graph}|TASK RUN
assist continue|TASK RUN
run history|TASK
run history|TASK RUN
questions answer|RUN ANSWER_FILE
candidate {show,manifest,approve}|TASK RUN
candidate {publish,reconcile}|TASK RUN DIGEST
report {self,self-financial,aggregate}|WEEK
report member|MEMBER WEEK
report task|TASK
report outcome|TASK OUTCOME_FILE
usage|FROM_UTC TO_UTC
observe {execution,financial,self-financial,quality,providers}|FROM_DAY UNTIL_DAY
observe run|TASK RUN [SEQUENCE]
observe {run-governance,run-unresolved,run-incidents,run-provider-evidence}|TASK RUN
observe exception-history|WORKSPACE GRANT [HISTORY_CURSOR]
observe incident|RULE
observe policy|RULE AFTER_POLICY_VERSION
observe ack|RULE REVISION
recovery resolve|JOB DISPATCH SOURCE_VERSION
platform plan|BASE_REVISION ADMISSION DISPATCH_SWITCH PUBLICATION [DISABLED_PROVIDER...]
platform stage|OPERATION VERSION BASE_REVISION ADMISSION DISPATCH_SWITCH PUBLICATION [DISABLED_PROVIDER...]
platform {activate,rollback}|OPERATION VERSION BASE_REVISION LIFECYCLE_SOURCE
platform maintenance {begin,end}|OPERATION MAINTENANCE_EPOCH
platform qualification start|OPERATION
platform qualification status|QUALIFICATION_OPERATION
platform credential|REFERENCE_SHA256
platform {validate-credential,verify-credential-custody}|OPERATION REFERENCE_SHA256 CREDENTIAL_VERSION RECEIPT_SHA256
platform create-workspace|OPERATION GRANT_SHA256 DISPLAY_NAME
platform {recovery-receipt,billing-reconcile}|WORKSPACE JOB RECEIPT SOURCE_VERSION
platform ceiling|OPERATION ACCOUNT ACCOUNT_VERSION CEILING
platform {models,models-receipt}|MODEL_PROVIDER
platform model-qualification|PROVIDER
platform allocation {metered,prepaid} create|OPERATION ACCOUNT_VERSION TO_ACCOUNT AMOUNT
platform allocation {metered,prepaid} transfer|OPERATION ACCOUNT_VERSION FROM_ACCOUNT TO_ACCOUNT AMOUNT
platform allocation {metered,prepaid} reverse|OPERATION ACCOUNT_VERSION SOURCE_VERSION
platform {routing,execution} declare|OPERATION VERSION INVENTORY BASE TARGET
platform {routing,execution} activate|OPERATION VERSION INVENTORY BASE TARGET DECLARATION SOURCE_VERSION
platform provider-registration declare|OPERATION VERSION INVENTORY BASE PROVIDER REGISTRATION_ACTION TARGET
platform provider-registration activate|OPERATION VERSION INVENTORY BASE PROVIDER REGISTRATION_ACTION TARGET DECLARATION SOURCE_VERSION
platform provider-config input-limits set|OPERATION REVISION PROVIDER WORDS BYTES
platform provider-config plan|VERSION INVENTORY GENERATION
platform provider-config stage|OPERATION VERSION INVENTORY GENERATION PLAN_SHA256
platform {telemetry-profile,engineering} stage|OPERATION VERSION INVENTORY GENERATION
platform {provider-config,telemetry-profile,engineering} {activate,rollback}|OPERATION VERSION INVENTORY LIFECYCLE_SOURCE
'''.strip().splitlines():
    pattern, operands = row.split('|')
    for topic in expand(pattern):
        LEAF_OPERANDS.setdefault(topic, []).append(operands)


# Independent managed launcher prerequisites. All other managed leaves
# require workspace selection and accept an optional management CA.
MANAGED_PRIVATE_CA = {'run export-intent'}
MANAGED_WORKSPACE_OPTIONAL = {
    topic
    for row in '''
bootstrap {status,personal-workspace}
workspace list
observe exception-history
platform {capabilities,configuration,observability,infrastructure,runtime,queue,trust,incidents,providers,finance}
platform {governance,governance-rules,governance-decisions,governance-exceptions,telemetry-deliveries,quality,drift}
platform {plan,stage,activate,rollback,lifecycle,ceiling,billing-reconcile,recovery-receipt,create-workspace}
platform {credentials,credential,validate-credential,verify-credential-custody,models,models-receipt,model-qualification}
platform maintenance {status,begin,end}
platform finance personal-capacity
platform allocation {metered,prepaid}
platform allocation {metered,prepaid} {create,transfer,reverse}
platform {routing,execution,provider-registration}
platform {routing,execution,provider-registration} {declare,activate}
platform provider-config
platform provider-config input-limits
platform provider-config input-limits set
platform provider-config {plan,stage,activate,rollback}
platform telemetry-profile
platform telemetry-profile {stage,activate,rollback}
platform engineering {generations,stage,activate,rollback}
'''.strip().splitlines()
    for topic in expand(row)
}


# Independent pagination contract keyed by command and positional arity
# (including command words). The two run history forms use different cursors.
PAGE_FLAGS = {
    **{(topic, 2): ('--after', '--limit') for topic in (
        'workspace list', 'project list', 'task list', 'questions list',
        'recovery list', 'platform finance')},
    **{(topic, 3): ('--after', '--limit') for topic in (
        'project members', 'project profiles', 'run history')},
    ('observe run-governance', 4): ('--after', '--limit'),
    ('run history', 4): ('--after-version', '--limit'),
    ('platform governance', 2): ('--before',),
    ('platform governance-decisions', 2): ('--before',),
}
PAGE_VALUES = {'--after': UUID, '--after-version': '0', '--before': '1', '--limit': '1'}

# Independent request expectations. @ is the API root; ~ is the selected
# workspace root. + requires a JSON body. A $ is the corresponding selector
# (last selector first, numbered only when more than one is needed).
REQUESTS = {}
for row in '''
bootstrap status|GET @bootstrap/status
bootstrap personal-workspace|POST+ @bootstrap/personal-workspace
workspace list|GET @session/workspaces
workspace|GET @workspaces/{0}/membership
workspace settings|GET ~settings
workspace providers|GET @configuration/workspaces/11111111-1111-4111-8111-111111111111/providers/eligibility
workspace provider-readiness|GET @configuration/workspaces/11111111-1111-4111-8111-111111111111/providers/readiness
workspace delegated-providers|GET ~delegations/provider-eligibility
workspace provider-delegation|GET ~delegations/{0}
workspace change-provider-delegation|POST+ ~delegations/changes
workspace routing-policy|GET @configuration/workspaces/11111111-1111-4111-8111-111111111111/providers/routing
workspace restrict-routing|POST+ @configuration/workspaces/11111111-1111-4111-8111-111111111111/providers/routing
workspace governance-delegation|GET ~governance/delegations/{0}/{1}
workspace set-governance-delegation|POST+ ~governance/delegations/{0}/{1}
workspace governance-evidence|GET ~governance/evidence/{0}/{1}
workspace {provider-input-limits,restrict-providers}|POST+ @configuration/workspaces/11111111-1111-4111-8111-111111111111/providers/eligibility
workspace allowance|PUT ~funding-allowances/{0}?funding={1}&limitUsd={2}&openingConsumedUsd={3}
workspace rename|POST+ ~settings/display-name
project list|GET ~projects
project create|POST+ ~projects
project {members,profiles}|GET ~projects/{0}/$
project set-member|POST+ ~projects/{0}/members
project save-profile|POST+ ~projects/{0}/profiles
task list|GET ~backlog
task show|GET ~backlog/{0}
task assign|PUT ~backlog/{0}/assignment?revision={1}&owner={2}
source status|GET ~work-sources/{0}?container={1}
source sync|POST ~work-sources/{0}/sync?container={1}
source reconcile|POST ~work-sources/{0}/sync?container={1}&reconcile=true
run intent|POST+ ~engineering/intents
run capture-source|POST ~engineering/intents/{0}/source
run execute-intent|POST ~engineering/intents/{0}/execute
run review-intent|GET ~engineering/intents/{0}/candidate
run export-intent|GET ~engineering/intents/{0}/candidate/export
run apply-intent|GATE interactive-approval-required
run start|POST ~backlog/{0}/runs/{1}?mode={2}
{run,assist} continue|POST ~backlog/{0}/runs/{1}/continue
run cancel|POST ~backlog/{0}/runs/{1}/cancel
run show|GET ~backlog/{0}/runs/{1}
run {output,graph}|GET ~backlog/{0}/runs/{1}/$
run history|GET ~backlog/{0}/runs
questions list|GET ~questions
questions answer|POST+ @runs/{0}/clarification/answer
candidate show|GET ~backlog/{0}/runs/{1}/candidate/review
candidate manifest|GET ~backlog/{0}/runs/{1}/candidate/publication
candidate approve|GATE interactive-approval-required
candidate {publish,reconcile}|POST ~backlog/{0}/runs/{1}/candidate/publication/{2}/$
report self|GET ~reports/self?week={0}
report self-financial|GET ~reports/self/financial?week={0}
report aggregate|GET ~reports/aggregate?week={0}
report member|GET ~reports/members/{0}?week={1}
report task|GET ~reports/tasks/{0}
report outcome|GATE interactive-outcome-confirmation-required
balance|GET ~balance
usage|GET ~activity/self?fromUtc={0}&toUtc={1}
observe {execution,financial,self-financial,quality,providers}|GET ~observability/$?from={0}&until={1}
observe run|GET ~observability/tasks/{0}/runs/{1}
observe run-governance|GET ~self/governance?task={0}&run={1}
observe run-unresolved|GET ~self/unresolved?task={0}&run={1}
observe run-incidents|GET ~self/incidents?task={0}&run={1}
observe run-provider-evidence|GET ~self/provider-evidence?task={0}&run={1}
observe exception-history|GET @workspaces/{0}/governance/exception-history/{1}
observe {incidents,policies}|GET ~observability/$
observe incident|GET ~observability/incidents/{0}/history
observe policy|GET ~observability/policies/{0}/versions?after={1}
observe ack|POST ~observability/incidents/{0}/ack?revision={1}
recovery list|GET ~reconciliation
recovery resolve|POST ~reconciliation/{0}/receipts/{1}?version={2}
platform capabilities|GET @session/capabilities
platform {configuration,observability,infrastructure,runtime,queue,trust,providers,finance,governance}|GET @platform/$
platform lifecycle|GET @platform/configuration/lifecycle
platform maintenance status|GET @platform/configuration/maintenance
platform maintenance {begin,end}|POST+ @platform/configuration/maintenance
platform finance personal-capacity|GET @platform/finance/personal-capacity
platform incidents|GET @platform/observability/incidents
platform governance-rules|GET @platform/governance/rules
platform governance-decisions|GET @platform/governance/decisions
platform governance-exceptions|GET @platform/governance/exceptions
platform telemetry-deliveries|GET @platform/observability/deliveries
platform {quality,drift}|GET @platform/observability/$
platform {plan,stage,activate,rollback}|POST+ @platform/configuration/$
platform qualification start|POST @platform/personal-qualification/{0}
platform qualification status|GET @platform/personal-qualification/{0}
platform credentials|GET @platform/credential-references
platform credential|GET @platform/credential-references/{0}
platform validate-credential|POST+ @platform/credential-references/{1}/operations
platform verify-credential-custody|POST+ @platform/credential-references/{1}/custody-verification
platform create-workspace|POST+ @platform/workspaces/changes
platform recovery-receipt|GET @platform/recovery/receipts?workspace={0}&job={1}&receipt={2}&version={3}
platform billing-reconcile|POST+ @platform/billing/reconciliation
platform ceiling|POST+ @platform/finance/ceiling
platform models|POST @platform/providers/{0}/models
platform models-receipt|POST @platform/providers/{0}/models/receipt
platform model-qualification|GET @platform/providers/model-qualification?provider={0}
platform allocation {metered,prepaid}|GET @configuration/installation/funding/$
platform allocation {metered,prepaid} {create,transfer,reverse}|POST+ @configuration/installation/funding/$1
platform {routing,execution}|GET @configuration/installation/$/engineering
platform {routing,execution} {declare,activate}|POST+ @configuration/installation/$1/engineering/$
platform provider-registration|GET @platform/provider-registrations
platform provider-registration {declare,activate}|POST+ @platform/provider-registrations/$
platform provider-config|GET @platform/provider-configuration
platform provider-config input-limits|GET @platform/provider-configuration/input-limits
platform provider-config input-limits set|POST+ @platform/provider-configuration/input-limits
platform provider-config {plan,stage,activate,rollback}|POST+ @platform/provider-configuration/$
platform telemetry-profile|GET @configuration/installation/telemetry/operations
platform telemetry-profile {stage,activate,rollback}|POST+ @configuration/installation/telemetry/operations/$
platform engineering generations|GET @platform/engineering/generations
platform engineering {stage,activate,rollback}|POST+ @platform/engineering/$
logout|SESSION
'''.strip().splitlines():
    pattern, signature = row.split('|')
    for topic in expand(pattern):
        parts = topic.split()
        target = signature.replace('$1', parts[-2]) if '$1' in signature else signature
        REQUESTS[topic] = target.replace('$', parts[-1])


def build_probe(workspace):
    # Only the framework is needed to compile the probe. Load the exact DLL
    # (and its adjacent dependencies) at runtime rather than rebuilding it.
    config = json.loads(DLL.with_suffix('.runtimeconfig.json').read_text())
    tfm = config['runtimeOptions']['tfm']
    project = workspace / 'Probe.csproj'
    project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
      <OutputType>Exe</OutputType><TargetFramework>{escape(tfm)}</TargetFramework>
      <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
    </PropertyGroup></Project>''')
    (workspace / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (workspace / 'Program.cs').write_text(PROBE)
    (workspace / 'prompt.txt').write_text('Offline parity fixture')
    (workspace / 'empty-prompt.txt').write_bytes(b'')
    (workspace / 'invalid-answer.json').write_text('{"version":1}')
    (workspace / 'malformed-answer.json').write_text('{')
    (workspace / '--help').write_text('Offline parity fixture')
    (workspace / 'answer.json').write_text(json.dumps(dict(scope={'workspace': UUID}, version=1, values={'example': 'offline'})))
    env = dict(os.environ, DOTNET_CLI_HOME=directory_string(workspace), DOTNET_CLI_TELEMETRY_OPTOUT='1',
               DOTNET_NOLOGO='1', MSBUILDDISABLENODEREUSE='1', COLUMNS='120')
    build = subprocess.run(['dotnet', 'build', str(project), '-o', 'out', '-v:q',
                            '-p:NuGetAudit=false', '-p:UseSharedCompilation=false'],
                           cwd=workspace, env=env, stdin=subprocess.DEVNULL,
                           capture_output=True, text=True, timeout=40, check=False)
    if build.returncode:
        raise AssertionError(build.stdout + build.stderr)

    def probe(*, width=120, **payload):
        result = subprocess.run(['dotnet', 'out/Probe.dll', str(DLL), UUID], cwd=workspace,
                                env=dict(env, COLUMNS=str(width)),
                                input=json.dumps(payload), text=True, capture_output=True, timeout=20, check=False)
        if result.returncode or result.stderr:
            raise AssertionError(result.stdout + result.stderr)
        return json.loads(result.stdout)
    return probe


def directory_string(path):
    return os.fspath(path)


PROBE = r'''
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

var binary = args[0];
var workspace = Guid.Parse(args[1]);
var resolver = new AssemblyDependencyResolver(binary);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var path = resolver.ResolveAssemblyToPath(name);
    return path is null ? null : context.LoadFromAssemblyPath(path);
};
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(binary);
var help = assembly.GetType("Confluxor.Cli.CommandHelp", throwOnError: true)!;
var clientType = assembly.GetType("Confluxor.Cli.EngineerClient", throwOnError: true)!;
MethodInfo HelpMethod(string name) => help.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
using var input = JsonDocument.Parse(Console.In.ReadToEnd());
var root = input.RootElement;
var origin = new Uri(root.TryGetProperty("origin", out var originValue) ? originValue.GetString()! : "https://127.0.0.1:1/");
var privateLoopback = !root.TryGetProperty("privateLoopback", out var privateValue) || privateValue.GetBoolean();
if (root.TryGetProperty("managedWorkspaceDenied", out var managedDenial) && managedDenial.GetBoolean())
{
    using var handler = new RecordingHandler { Selecting = false };
    using var http = new HttpClient(handler);
    var client = Activator.CreateInstance(clientType, http, origin, Console.Out, privateLoopback)!;
    clientType.GetMethod("SignIn")!.Invoke(client, [RecordingHandler.Token]);
    var stdout = Console.Out;
    var stderr = Console.Error;
    using var output = new StringWriter();
    using var diagnostic = new StringWriter();
    int? exit;
    try
    {
        Console.SetOut(output);
        Console.SetError(diagnostic);
        string[] command = ["task", "show", workspace.ToString("D")];
        exit = await (Task<int?>)HelpMethod("SelectManagedWorkspaceAsync").Invoke(null,
            [client, workspace, command, root.GetProperty("jsonMode").GetBoolean()])!;
    }
    finally { Console.SetOut(stdout); Console.SetError(stderr); }
    Console.WriteLine(JsonSerializer.Serialize(new { exit, stdout = output.ToString(),
        diagnostic = diagnostic.ToString(), requests = handler.Requests }));
    return;
}
if (root.TryGetProperty("sessionLines", out var sessionLines))
{
    using var handler = new RecordingHandler
    {
        FallbackStatus = root.TryGetProperty("sessionHttpStatus", out var sessionStatus)
            ? (HttpStatusCode)sessionStatus.GetInt32() : HttpStatusCode.NotFound,
        InteractiveResponses = root.TryGetProperty("interactiveResponses", out var sessionResponses)
            ? sessionResponses.Deserialize<Dictionary<string, JsonElement>>() : null
    };
    using var http = new HttpClient(handler);
    using var output = new StringWriter();
    using var diagnostic = new StringWriter();
    using var commands = new StringReader(string.Join("\n", sessionLines.Deserialize<string[]>()!));
    var client = Activator.CreateInstance(clientType, http, origin, output, privateLoopback)!;
    clientType.GetMethod("SignIn")!.Invoke(client, [RecordingHandler.Token]);
    if (!root.TryGetProperty("sessionUnselected", out var unselected) || !unselected.GetBoolean())
    {
        var select = (Task<bool>)clientType.GetMethod("SelectWorkspaceAsync")!.Invoke(client, [workspace, CancellationToken.None])!;
        if (!await select || handler.Requests.Count != 1) throw new InvalidOperationException("Fixture workspace selection");
        handler.Requests.Clear();
    }
    handler.Selecting = false;
    var stdin = Console.In;
    var stdout = Console.Out;
    var stderr = Console.Error;
    int exit;
    try
    {
        Console.SetIn(commands);
        Console.SetOut(output);
        Console.SetError(diagnostic);
        var local = root.TryGetProperty("localSession", out var localSession) && localSession.GetBoolean();
        exit = await (Task<int>)HelpMethod("RunSessionAsync").Invoke(null,
            [client, local, privateLoopback && origin.IsLoopback])!;
    }
    finally { Console.SetIn(stdin); Console.SetOut(stdout); Console.SetError(stderr); }
    var signedIn = (bool)clientType.GetProperty("IsSignedIn")!.GetValue(client)!;
    Console.WriteLine(JsonSerializer.Serialize(new { exit, signedIn, stdout = output.ToString(),
        diagnostic = diagnostic.ToString(), requests = handler.Requests }));
    return;
}
var denyDefault = root.TryGetProperty("localDefaultDenied", out var denied) && denied.GetBoolean();
var bootstrapOwner = root.TryGetProperty("localBootstrapOwner", out var owner) && owner.GetBoolean();
if (root.TryGetProperty("localWorkspacePage", out var page) || denyDefault || bootstrapOwner)
{
    using var handler = new RecordingHandler { Selecting = false };
    using var http = new HttpClient(handler);
    using var output = new StringWriter();
    var client = Activator.CreateInstance(clientType, http, origin, output, privateLoopback)!;
    clientType.GetMethod("SignIn")!.Invoke(client, [RecordingHandler.Token]);
    if (denyDefault) page = JsonSerializer.SerializeToElement(new { defaultPersonalWorkspace = workspace });
    string[] command = root.TryGetProperty("localCommand", out var localCommand)
        ? localCommand.Deserialize<string[]>()! : ["task", "show", workspace.ToString("D")];
    var stderr = Console.Error;
    using var guidance = new StringWriter();
    string? failureMessage = null;
    int? exit;
    try
    {
        Console.SetError(guidance);
        // Capture the message handed back to the existing launcher renderer.
        Func<string, int> failure = message => { failureMessage = message; return 2; };
        exit = bootstrapOwner ? null : await (Task<int?>)HelpMethod("SelectLocalDefaultWorkspaceAsync").Invoke(null,
            [client, page, command, failure])!;
        if (exit is null)
            exit = await (Task<int>)HelpMethod("ExecuteOneShotAsync").Invoke(null,
                [client, command, true, true, false, bootstrapOwner])!;
    }
    finally { Console.SetError(stderr); }
    var wire = output.ToString();
    JsonElement? result = wire.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(wire);
    Console.WriteLine(JsonSerializer.Serialize(new { exit, result, failureMessage, guidance = guidance.ToString(), requests = handler.Requests }));
    return;
}
var rendered = new List<string>();
var vectors = new List<object>();
foreach (var topic in root.GetProperty("topics").EnumerateArray())
{
    using var writer = new StringWriter();
    HelpMethod("Show").Invoke(null, [topic.Deserialize<string[]>()!, writer]);
    rendered.Add(writer.ToString());
}
foreach (var vector in root.GetProperty("vectors").EnumerateArray())
{
    var command = vector.Deserialize<string[]>()!;
    var stdout = Console.Out;
    var stderr = Console.Error;
    using var helpOut = new StringWriter();
    using var helpError = new StringWriter();
    object? helpExit;
    try
    {
        Console.SetOut(helpOut);
        Console.SetError(helpError);
        helpExit = HelpMethod("Handle").Invoke(null, [command, true, Array.Empty<string>(), false, null]);
    }
    finally { Console.SetOut(stdout); Console.SetError(stderr); }
    var check = HelpMethod("Check").Invoke(null, [command, false]);
    var interactive = root.TryGetProperty("interactiveResponses", out var responses);
    using var handler = new RecordingHandler
    {
        WaitFirst = root.TryGetProperty("waitFirst", out var waitFirst) && waitFirst.GetBoolean(),
        FallbackStatus = root.TryGetProperty("httpStatus", out var httpStatus)
            ? (HttpStatusCode)httpStatus.GetInt32() : HttpStatusCode.NotFound,
        InteractiveResponses = interactive ? responses.Deserialize<Dictionary<string, JsonElement>>() : null
    };
    using var http = new HttpClient(handler);
    using var output = new StringWriter();
    var client = Activator.CreateInstance(clientType, http, origin, output, privateLoopback)!;
    clientType.GetMethod("SignIn")!.Invoke(client, [RecordingHandler.Token]);
    var select = (Task<bool>)clientType.GetMethod("SelectWorkspaceAsync")!.Invoke(client, [workspace, CancellationToken.None])!;
    if (!await select || handler.Requests.Count != 1) throw new InvalidOperationException("Fixture workspace selection");
    handler.Requests.Clear();
    handler.Selecting = false;
    if (interactive)
    {
        var confirmations = new List<object>();
        Func<string, Task<string?>> confirm = prompt =>
        {
            confirmations.Add(new { prompt, requestCount = handler.Requests.Count, output = OutputLines(output) });
            return Task.FromResult(root.GetProperty("interactiveAnswer").GetString());
        };
        var interactiveExit = await (Task<int>)clientType.GetMethod("ExecuteAsync")!.Invoke(client,
            [command, false, true, confirm, CancellationToken.None])!;
        vectors.Add(new { exit = interactiveExit, confirmations, output = OutputLines(output), requests = handler.Requests });
        continue;
    }
    using var executionError = new StringWriter();
    int exit;
    try
    {
        Console.SetError(executionError);
        var local = root.TryGetProperty("localExecution", out var localExecution) && localExecution.GetBoolean();
        exit = await (Task<int>)HelpMethod("ExecuteOneShotAsync").Invoke(null,
            [client, command, true, local, privateLoopback && origin.IsLoopback, false])!;
    }
    finally { Console.SetError(stderr); }
    var wire = output.ToString();
    vectors.Add(new { check, helpExit, helpOut = helpOut.ToString(), helpError = helpError.ToString(), exit,
        stdout = wire, executionError = executionError.ToString(), result = JsonSerializer.Deserialize<JsonElement>(wire),
        requests = handler.Requests, encoderBody = handler.Requests.Count == 1 ? DirectEncoder(PositionalWords(command)) : null });
}
Console.WriteLine(JsonSerializer.Serialize(new { help = rendered, vectors,
    informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown" }));

static JsonElement[] OutputLines(StringWriter output) => output.ToString()
    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
    .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

// Normalize only the vector sent to the direct encoder. The executor above
// receives the original vector, so its suffix handling is still under test.
static string[] PositionalWords(string[] words)
{
    if (words.Length > 2 && words[^2] == "--poll" && int.TryParse(words[^1], out var count) && count is >= 1 and <= 20)
        words = words[..^2];
    while (words.Length >= 4 && words is not ["project", "create" or "set-member" or "save-profile", ..] &&
        words is not ["run", "intent", ..] && words[^2] is ("--after" or "--limit" or "--after-version" or "--before"))
        words = words[..^2];
    return words;
}

// The independent wire fixtures in Python specify the payload for supplied
// encoders. For the remaining encoders, also check the dispatch adapter against
// direct calls with the intended arguments, including the selected workspace.
JsonElement? DirectEncoder(string[] words)
{
    byte[] Call(string type, string method, params object?[] supplied)
    {
        var options = assembly.GetType("Confluxor.Cli." + type, throwOnError: true)!
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.Name == method && m.GetParameters().Length >= supplied.Length &&
                m.GetParameters().Skip(supplied.Length).All(p => p.IsOptional));
        var target = options.OrderBy(m => m.GetParameters().Length).First();
        var actual = supplied.Concat(target.GetParameters().Skip(supplied.Length).Select(p => p.DefaultValue)).ToArray();
        return (byte[])target.Invoke(null, actual)!;
    }

    var body = words switch
    {
        ["platform", "routing" or "execution", "declare" or "activate", .. var values] =>
            Call("EngineeringRoutingCommand", "Encode", values),
        ["platform", "provider-config", "input-limits", "set", var op, var rev, var provider, var count, var size] =>
            Call("SubscriptionInputLimitCommand", "Installation", op, rev, provider, count, size, null),
        ["workspace", "provider-input-limits", var op, var rev, var inventory, var effective, .. var limits] =>
            Call("SubscriptionInputLimitCommand", "Workspace", workspace, op, rev, inventory, effective, limits, null),
        ["workspace", "restrict-providers", var op, var rev, var inventory, .. var providers] =>
            Call("WorkspaceProviderCommand", "Encode", op, rev, inventory, providers),
        ["workspace", "rename", var op, var rev, var policy, var name] =>
            Call("WorkspaceDisplayName", "Encode", op, rev, policy, name),
        ["workspace", "restrict-routing", var op, var rev, var inventory, var fallback, var providers, var funding, .. var models] =>
            Call("WorkspacePolicyCommand", "Routing", workspace, op, rev, inventory, fallback, providers, funding, models, null),
        ["workspace", "change-provider-delegation", var op, var recipient, var rev, var grant, var disposition, .. var expiry] =>
            Call("WorkspaceDelegationCommand", "Encode", workspace, op, recipient, rev, grant, disposition, expiry, null),
        ["workspace", "set-governance-delegation", var principal, var rule, var op, var rev, var grant, var version, var policy, var disposition, .. var expiry] =>
            Call("WorkspacePolicyCommand", "Governance", workspace, Guid.Parse(principal), Guid.Parse(rule), op, rev, grant, version, policy, disposition, expiry, null),
        _ => null
    };
    return body is null ? null : JsonSerializer.Deserialize<JsonElement>(body);
}

sealed class RecordingHandler : HttpMessageHandler
{
    internal const string Token = "offline-fixture-not-a-credential";
    internal bool Selecting = true;
    internal bool WaitFirst;
    internal HttpStatusCode FallbackStatus = HttpStatusCode.NotFound;
    internal Dictionary<string, JsonElement>? InteractiveResponses;
    internal readonly List<object> Requests = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new { method = request.Method.Method, target = request.RequestUri!.PathAndQuery,
            noStore = request.Headers.CacheControl?.NoStore == true,
            testAuthorization = request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == Token,
            contentType = request.Content?.Headers.ContentType?.MediaType,
            body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken) });
        if (!Selecting && InteractiveResponses is not null)
        {
            if (request.Method == HttpMethod.Get && InteractiveResponses.TryGetValue(request.RequestUri!.PathAndQuery, out var data))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data.GetRawText()) };
            if (request.Method == HttpMethod.Post)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        }
        var code = Selecting ? HttpStatusCode.OK : !WaitFirst ? FallbackStatus :
            Requests.Count == 1 ? HttpStatusCode.Accepted : HttpStatusCode.OK;
        return new HttpResponseMessage(code) { Content = new StringContent("") };
    }
}
'''


if __name__ == '__main__':
    unittest.main()
