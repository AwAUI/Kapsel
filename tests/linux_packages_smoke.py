"""Build DEB and RPM packages with the CLI, then install, run, upgrade and remove them in clean containers.

`build` needs a Linux host with the .NET SDK, dpkg-deb and rpmbuild. `verify` needs Docker only,
so the two steps can run on different machines."""

import argparse
import json
import pathlib
import platform
import subprocess
import sys

VERSIONS = ['1.0.0', '1.1.0']
# A name with a space and a description with a percent sign exercise quoting in the RPM spec.
RECIPE = {
    'schemaVersion': 1,
    'projects': {'desktop': {'path': 'Hello.csproj', 'framework': 'net10.0'}},
    'product': {'id': 'org.example.hello', 'name': 'Hello App', 'publisher': 'Kapsel Tests', 'licenseId': 'MIT'},
    'publish': {'configuration': 'Release', 'mode': 'selfContained'},
    'components': [{'id': 'help', 'name': 'Help', 'source': 'extras', 'destination': 'help'}],
}
PACKAGE = {'include': ['help'], 'packageName': 'hello-app', 'revision': 1, 'description': '100% offline "demo" app'}
# Format a date with a real culture: this loads ICU, which is only a run-time dependency.
PROGRAM = '''var help = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "help", "readme.txt"));
var version = typeof(Program).Assembly.GetName().Version!.ToString(3);
var day = new System.DateTime(2026, 1, 5).ToString("dddd", new System.Globalization.CultureInfo("de-DE"));
System.Console.WriteLine($"{version}|{help}|{day}");
'''


def run(*args, **options):
    result = subprocess.run([str(a) for a in args], stdout=subprocess.PIPE, encoding='utf-8', **options)
    if result.returncode:
        print(result.stdout, file=sys.stderr)
        result.check_returncode()
    return result.stdout.strip()


def build(cli, output, modes):
    arch = {'x86_64': 'x64', 'aarch64': 'arm64'}[platform.machine()]
    source = output / 'Demo App'
    (source / 'extras').mkdir(parents=True)
    (source / 'extras' / 'readme.txt').write_text('Offline help', encoding='utf-8')
    (source / 'Program.cs').write_text(PROGRAM, encoding='utf-8')
    (source / 'Hello.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>''', encoding='utf-8')
    for mode in modes:
        for version in VERSIONS:
            recipe = json.loads(json.dumps(RECIPE))
            recipe['product']['version'] = version
            recipe['targets'] = [
                {'format': 'deb', 'rid': 'linux-' + arch, 'maintainer': 'Tests <tests@example.org>', **PACKAGE},
                {'format': 'rpm', 'rid': 'linux-' + arch, **PACKAGE}]
            config = source / 'kapsel.json'
            config.write_text(json.dumps(recipe), encoding='utf-8')
            # Keep a space in the output path as well, because it ends up in the spec file.
            results = json.loads(run(cli, 'build', '--config', config, '--output', source / 'out',
                                     '--mode', mode, '--executor', 'local', '--json'))
            assert [r['status'] for r in results] == ['built', 'built'], results
            for result in results:
                package = pathlib.Path(result['directory']) / result['files'][0]['name']
                target = output / 'packages' / mode / f'{version}{package.suffix}'
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(package.read_bytes())
                print('Built', mode, package.name)


CHECK = '''
set -eu
check() {
  actual=$(hello-app)
  [ "$actual" = "$1|Offline help|Montag" ] || { echo "unexpected output: $actual" >&2; exit 1; }
  test -f /usr/share/applications/hello-app.desktop
}
removed() {
  test ! -e /usr/lib/hello-app
  test ! -L /usr/bin/hello-app
}
'''
# Dependencies stay cached in the container, so only the first mode downloads them.
DEB = CHECK + '''
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq -o Acquire::Retries=3
for mode in "$@"; do
  apt-get install -y -qq -o Acquire::Retries=3 "/packages/$mode/1.0.0.deb" >/dev/null
  check 1.0.0
  dpkg-query -W -f '${Depends}\\n' hello-app | grep -q libicu
  apt-get install -y -qq -o Acquire::Retries=3 "/packages/$mode/1.1.0.deb" >/dev/null
  check 1.1.0
  apt-get remove -y -qq hello-app >/dev/null
  removed
  echo "passed: $mode"
done
'''
RPM = CHECK + '''
dnf() { command dnf -y -q --setopt=keepcache=1 --setopt=install_weak_deps=0 "$@" >/dev/null; }
for mode in "$@"; do
  dnf install "/packages/$mode/1.0.0.rpm"
  check 1.0.0
  test "$(rpm -q --qf '%{SUMMARY}|%{LICENSE}|%{VENDOR}' hello-app)" = '100% offline "demo" app|MIT|Kapsel Tests'
  test -z "$(rpm -q --provides hello-app | grep '[.]so' || true)"
  rpm -V hello-app
  test "$(stat -c '%U %a' /usr/lib/hello-app)" = 'root 755'
  dnf upgrade "/packages/$mode/1.1.0.rpm"
  check 1.1.0
  test "$(rpm -q hello-app | wc -l)" = 1
  dnf remove hello-app
  removed
  echo "passed: $mode"
done
'''


def verify(output, images):
    packages = (output / 'packages').resolve()
    modes = sorted(p.name for p in packages.iterdir())
    assert modes, 'Run the build step first'
    # One container per distribution, side by side. Report every failure.
    jobs = [(image, subprocess.Popen(
        ['docker', 'run', '--rm', '-v', f'{packages}:/packages:ro', image, 'sh', '-c', RPM if 'fedora' in image else DEB, 'sh', *modes],
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding='utf-8')) for image in images]
    failed = []
    for image, job in jobs:
        log = job.communicate()[0]
        passed = job.returncode == 0 and all(f'passed: {mode}' in log for mode in modes)
        print('Install, launch, upgrade and removal', 'passed:' if passed else 'FAILED:', image, *modes, flush=True)
        if not passed:
            failed.append(image)
            print(log, flush=True)
    if failed:
        sys.exit(1)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('step', choices=['build', 'verify'])
    parser.add_argument('--output', type=pathlib.Path, required=True)
    parser.add_argument('--cli', type=pathlib.Path)
    parser.add_argument('--mode', action='append', choices=['selfContained', 'singleFile', 'nativeAot'])
    parser.add_argument('--image', action='append')
    args = parser.parse_args()
    if args.step == 'build':
        build(args.cli.resolve(), args.output.resolve(), args.mode or ['selfContained', 'singleFile'])
    else:
        verify(args.output, args.image or ['fedora:latest', 'debian:stable', 'ubuntu:24.04'])
