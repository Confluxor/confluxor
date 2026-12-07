// Offline check of the exact dependency resolution used by both browser suites.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const {createRequire} = require('node:module');
const {execFileSync} = require('node:child_process');
const lock = require('./package-lock.json');
const trees = require('./package-trees.json');

function treeDigest(root, browser = false) {
  const files = [];
  function visit(relative) {
    for (const item of fs.readdirSync(path.join(root, relative), {withFileTypes: true})) {
      const name = relative ? relative + '/' + item.name : item.name;
      if (item.isDirectory()) visit(name);
      else if (item.isFile() || (browser && item.isSymbolicLink())) {
        if (!browser || !['DEPENDENCIES_VALIDATED', 'INSTALLATION_COMPLETE'].includes(name)) files.push(name);
      }
      else throw new Error('Unexpected package entry ' + name);
    }
  }
  visit('');
  const digest = crypto.createHash('sha256');
  const buffer = Buffer.alloc(1024 * 1024);
  for (const name of files.sort()) {
    digest.update(name + '\0');
    const file = path.join(root, name);
    if (fs.lstatSync(file).isSymbolicLink()) {
      digest.update('symlink:' + fs.readlinkSync(file) + '\0');
      continue;
    }
    const content = crypto.createHash('sha256');
    const fd = fs.openSync(file, 'r');
    try {
      let bytes;
      while ((bytes = fs.readSync(fd, buffer)) > 0) content.update(buffer.subarray(0, bytes));
    } finally {
      fs.closeSync(fd);
    }
    digest.update(content.digest());
  }
  return digest.digest('hex');
}

function verifyPackage(root, name) {
  const pkg = JSON.parse(fs.readFileSync(path.join(root, 'package.json')));
  const expected = lock.packages['node_modules/' + name].version;
  if (pkg.name !== name || pkg.version !== expected)
    throw new Error('Expected ' + name + ' ' + expected + ', found ' + pkg.name + ' ' + pkg.version);
  if (treeDigest(root) !== trees[name]) throw new Error('Install integrity mismatch for ' + name);
}

function check() {
  if (Number(process.versions.node.split('.')[0]) < 20) throw new Error('Node.js 20 or later required');
  const module = path.resolve(process.argv[2]);
  const packageRoot = path.dirname(require.resolve(module));
  verifyPackage(packageRoot, 'playwright');
  const resolveDependency = createRequire(path.join(packageRoot, 'index.js'));
  const core = path.dirname(resolveDependency.resolve('playwright-core/package.json'));
  verifyPackage(core, 'playwright-core');
  const browsers = JSON.parse(fs.readFileSync(path.join(core, 'browsers.json'))).browsers;
  const chromium = browsers.find(item => item.name === 'chromium');
  const shell = browsers.find(item => item.name === 'chromium-headless-shell');
  const executable = require(module).chromium.executablePath();
  fs.accessSync(executable, fs.constants.X_OK);
  let directory = path.dirname(executable);
  while (path.basename(directory) !== 'chromium-' + chromium.revision) {
    const parent = path.dirname(directory);
    if (parent === directory) throw new Error('Unexpected Chromium executable location');
    directory = parent;
  }
  const shellRoot = path.join(path.dirname(directory), 'chromium_headless_shell-' + shell.revision);
  const reference = require('./browser-trees.json')[process.platform + '-' + process.arch];
  if (!reference) throw new Error('Missing browser artifact reference for ' + process.platform + '-' + process.arch);
  for (const artifact of [directory, shellRoot]) {
    if (treeDigest(artifact, true) !== reference[path.basename(artifact)])
      throw new Error('Browser artifact integrity mismatch for ' + path.basename(artifact));
  }
  const names = fs.readdirSync(shellRoot, {recursive: true}).filter(name =>
    ['chrome-headless-shell', 'chrome-headless-shell.exe'].includes(path.basename(name)));
  if (names.length !== 1) throw new Error('Expected exactly one pinned Chromium headless shell');
  // This identifies the executable without launching a browser session or navigating anywhere.
  const version = execFileSync(path.join(shellRoot, names[0]), ['--version'], {
    encoding: 'utf8', timeout: 10000, stdio: ['ignore', 'pipe', 'pipe']
  }).trim().split(/\s+/).at(-1);
  if (version !== shell.browserVersion) throw new Error('Unexpected headless Chromium version ' + version);
  return {playwright: lock.packages['node_modules/playwright'].version, chromium: version, build: shell.revision};
}

try {
  console.log(JSON.stringify(check()));
} catch (error) {
  console.error(error.message.split('\n')[0]);
  process.exitCode = 1;
}
