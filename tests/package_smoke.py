"""Publish a disposable, trusted app via the installed CLI and run it after extraction."""

import argparse
import hashlib
import json
import os
import pathlib
import stat
import platform
import shutil
import struct
import subprocess
import sys
import tarfile
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]


def run(*args, cwd=ROOT):
    result = subprocess.run(args, cwd=cwd, stdout=subprocess.PIPE, encoding='utf-8',
                            errors='replace' if args[0] == 'dotnet' else 'strict')
    if result.returncode:
        print(result.stdout, file=sys.stderr)
        result.check_returncode()
    return result.stdout.strip()


def single_artifact(result, mode):
    root = pathlib.Path(result['directory'])
    manifest = json.loads((root / 'manifest.json').read_text(encoding='utf-8'))
    assert result['status'] == 'built' and manifest['target'] == result['target']
    assert manifest['mode'] == mode and manifest['files'] == result['files']
    artifact, = manifest['files']
    package = root / artifact['name']
    assert package.stat().st_size == artifact['bytes']
    with package.open('rb') as stream:
        assert hashlib.file_digest(stream, 'sha256').hexdigest() == artifact['sha256']
    return package


def verify_pe(exe, rid):
    with exe.open('rb') as stream:
        assert stream.read(2) == b'MZ'
        stream.seek(60)
        stream.seek(struct.unpack('<I', stream.read(4))[0])
        assert stream.read(4) == b'PE\0\0'
        assert struct.unpack('<H', stream.read(2))[0] == {'win-arm64': 0xaa64, 'win-x64': 0x8664}[rid]
        stream.seek(18, os.SEEK_CUR)  # Remaining COFF header, then PE32+ magic.
        assert stream.read(2) == b'\x0b\x02'


def standalone_exe(base, result, mode):
    exe = single_artifact(result, mode)
    verify_pe(exe, result['target'].split(':')[0])
    # Leave the publish directory, sidecar and SDK project behind.
    isolated = base / ('独立 运行 ' + mode)
    isolated.mkdir()
    return shutil.copyfile(exe, isolated / 'Hello.exe')


def mac_delivery(base, cli, config, recipe, rid):
    """Round-trip a real signed bundle through the CI archive and a local gh stand-in."""
    recipe['targets'] = [{'format': 'app', 'rid': rid, 'include': ['help'], 'executor': 'github'}]
    recipe['remote'] = {'repository': 'example/kapsel-smoke', 'ref': 'main', 'workflow': 'package.yml'}
    config.write_text(json.dumps(recipe), encoding='utf-8')
    result, = json.loads(run(cli, 'build', '--ci', '--config', config, '--output', base / 'runner', '--json', cwd=base))
    runner = pathlib.Path(result['directory'])
    workflow = run(cli, 'workflow', '--config', config, cwd=base)
    for name in ['manifest.json', 'delivery.tar.gz']:
        assert f'/*/*/{rid}/app/{name}' in workflow and (runner / name).is_file()
    # Do not invoke GitHub, look up a real account, or use the developer's gh configuration.
    stub = base / 'stub'
    stub.mkdir()
    gh = stub / 'gh'
    gh.write_text('''#!/bin/sh
set -eu
cd "$FIXTURE"
sha=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
case "$1 $2" in
  'api user') echo local-fixture ;;
  'api repos/example/kapsel-smoke/actions/workflows/package.yml') echo active ;;
  'api repos/example/kapsel-smoke/commits/main') echo "$sha" ;;
  'workflow run')
    for arg in "$@"; do
      case "$arg" in request_id=*) echo "Kapsel ${arg#request_id=}" > request ;; esac
    done ;;
  'run list'|'run view')
    read -r title < request
    if [ "$2" = list ]; then printf '['; fi
    printf '{"databaseId":42,"displayTitle":"%s","headSha":"%s","status":"completed","conclusion":"success","jobs":[{"conclusion":"success"}]}' "$title" "$sha"
    if [ "$2" = list ]; then printf ']'; fi ;;
  'run download')
    while [ "$1" != --dir ]; do shift; done
    /bin/cp delivery.tar.gz manifest.json "$2/" ;;
  *) exit 1 ;;
esac
''', encoding='utf-8')
    gh.chmod(0o700)
    runtime = next(line for line in run('dotnet', '--list-runtimes').splitlines()
                   if line.startswith('Microsoft.NETCore.App 10.'))
    env = {'HOME': str(base), 'PATH': str(stub), 'FIXTURE': str(runner),
           'DOTNET_ROOT': str(pathlib.Path(runtime.split('[', 1)[1].rstrip(']')).parent.parent)}

    def invoke(*args):
        return subprocess.run([cli, *args, '--config', config, '--json'], stdout=subprocess.PIPE,
                              cwd=base, env=env, text=True)

    probe = invoke('probe')
    probe.check_returncode()
    assert json.loads(probe.stdout)['account'] == 'local-fixture'
    output = base / 'received'
    assert invoke('build', '--output', output).returncode == 2 and not (runner / 'request').exists()
    response = invoke('build', '--output', output, '--allow-remote')
    response.check_returncode()
    result, = json.loads(response.stdout)
    received = pathlib.Path(result['directory'])
    assert result['runUrl'].endswith('/42') and result['commit'] == 'a' * 40
    assert len(list(received.iterdir())) == 2
    bundle, = received.glob('*.app')
    run('codesign', '--verify', '--deep', '--strict', bundle)
    host = bundle / 'Contents' / 'MacOS'
    assert (host / 'help').is_symlink() and (host / 'help' / 'readme.txt').read_text() == 'Offline help'
    assert run(host / 'Hello', cwd=base) == 'Kapsel smoke OK'
    print('Offline GitHub dispatch and signed .app delivery round-trip passed')


def universal(base, cli, config, recipe, native_aot, intel):
    recipe['targets'] = [{'format': 'macZip', 'rid': 'osx-universal', 'include': ['help']}]
    config.write_text(json.dumps(recipe), encoding='utf-8')
    for mode in ['selfContained', 'singleFile'] + (['nativeAot'] if native_aot else []):
        output = base / ('universal-' + mode)
        result, = json.loads(run(cli, 'build', '--config', config, '--arch', 'universal',
                                  '--mode', mode, '--output', output, '--json', cwd=base))
        assert result['target'] == 'osx-universal:macZip' and result['route']['mode'] == mode
        root = pathlib.Path(result['directory'])
        run('ditto', '-x', '-k', root / result['files'][0]['name'], output)
        bundle = output / 'Hello.app'
        run('codesign', '--verify', '--deep', '--strict', bundle)
        host = bundle / 'Contents' / 'MacOS' / 'Hello'
        assert set(run('lipo', '-archs', host).split()) == {'arm64', 'x86_64'}
        expected = 'Arm64' if platform.machine() == 'arm64' else 'X64'
        assert run(host, '--slice', 'two words') == expected + ':Offline help:two words'
        if intel:
            assert run('arch', '-x86_64', host, '--slice', 'Intel') == 'X64:Offline help:Intel'
        print('Universal launch, resources and signature passed:', mode)


def test(base, native_aot, intel, cli_package):
    tools = base / 'tools'
    feed = base / 'feed'
    if cli_package:
        feed.mkdir()
        shutil.copyfile(cli_package, feed / cli_package.name)
    else:
        run('dotnet', 'pack', 'src/Kapsel.Cli', '-c', 'Release', '-o', feed)
    version = next(feed.glob('Kapsel.Cli.*.nupkg')).stem.removeprefix('Kapsel.Cli.')
    run('dotnet', 'tool', 'install', 'Kapsel.Cli', '--tool-path', tools,
        '--source', feed, '--version', version, cwd=base if cli_package else ROOT)
    windows = sys.platform == 'win32'
    mac = sys.platform == 'darwin'
    cli = tools / ('kapsel.exe' if windows else 'kapsel')
    folder = base / 'Demo App'
    folder.mkdir()
    project = folder / 'Hello.csproj'
    project.write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
    <Version>2.0.1</Version></PropertyGroup></Project>''', encoding='utf-8')
    (folder / 'Program.cs').write_text('''if (args.Length == 2 && args[0] == "--slice") {
        var help = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "help", "readme.txt"));
        System.Console.WriteLine($"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}:{help}:{args[1]}");
        return;
    }
    System.Console.WriteLine(
        System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported
        ? "Kapsel smoke OK" : "Kapsel NativeAOT OK");''', encoding='utf-8')
    help_dir = folder / 'extras' / 'help'
    help_dir.mkdir(parents=True)
    (help_dir / 'readme.txt').write_text('Offline help', encoding='utf-8')
    run(cli, 'init', project, cwd=base)
    catalog = json.loads(run(cli, 'catalog', '--arch', 'arm64', '--json', cwd=base))
    assert len(catalog) == 14 and all(f['architecture'] == 'arm64' for f in catalog)
    multi = folder / 'multi.json'
    run(cli, 'init', project, '--target', 'win-x64:portableExe', '--target', 'win-arm64:portableExe',
        '--target', 'osx-universal:macZip', '--config', multi, cwd=base)
    plan, = json.loads(run(cli, 'plan', '--config', multi, '--arch', 'arm64', '--json', cwd=base))
    assert plan['key'] == 'win-arm64:portableExe'
    workflow = run(cli, 'workflow', '--config', multi, '--arch', 'arm64', cwd=base)
    assert 'windows-11-arm' in workflow and 'win-x64' not in workflow and 'kapsel doctor' in workflow
    config = folder / 'kapsel.json'
    recipe = json.loads(config.read_text(encoding='utf-8'))
    target = recipe['targets'][0]
    target['format'] = 'portableZip' if windows else 'macZip' if mac else 'tarGz'
    recipe['targets'] = [{'format': target['format'], 'rid': target['rid'], 'include': ['help']}]
    config.write_text(json.dumps(recipe), encoding='utf-8')
    workflow = run(cli, 'workflow', '--config', config, cwd=base)
    assert '--config "Demo App/kapsel.json"' in workflow
    report = json.loads(run(cli, 'doctor', '--config', config, '--ci', '--json', cwd=base))
    assert report['ready'] and report['installedSdks'] and report['targets'][0]['ready']
    output = base / 'out'
    run(cli, 'build', '--config', config, '--output', output, '--dry-run', cwd=base)
    assert not output.exists()
    mismatch = subprocess.run([cli, 'build', '--ci', '--config', config, '--output', output, '--json'],
                              cwd=base, capture_output=True,
                              env={**os.environ, 'KAPSEL_CI_RECIPE': '0' * 64})
    assert mismatch.returncode == 2 and 'error' in json.loads(mismatch.stdout) and not output.exists()
    res, = json.loads(run(cli, 'build', '--config', config, '--output', output, '--json', cwd=base))
    package = single_artifact(res, 'selfContained')
    extracted = base / 'unpacked'
    if mac:
        run('ditto', '-x', '-k', package, extracted)
        bundle = extracted / 'Hello.app'
        run('codesign', '--verify', '--deep', '--strict', bundle)
        extracted = bundle / 'Contents' / 'MacOS'
    elif windows:
        extracted = base / '便携 ZIP'
        shutil.unpack_archive(package, extracted)
        verify_pe(extracted / 'Hello.exe', target['rid'])
        arch = {'win-x64': 'X64', 'win-arm64': 'Arm64'}[target['rid']]
        assert run(extracted / 'Hello.exe', '--slice', 'two words', cwd=base) == arch + ':Offline help:two words'
    else:
        with tarfile.open(package) as tar:
            tar.extractall(extracted, filter='data')
    assert (extracted / 'help' / 'readme.txt').read_text(encoding='utf-8') == 'Offline help'
    assert run(extracted / ('Hello.exe' if windows else 'Hello'), cwd=base) == 'Kapsel smoke OK'
    print('Packaging smoke test passed:', platform.system(), res['target'])

    if windows:
        rid = target['rid']
        assert rid == 'win-' + report['architecture']
        recipe['targets'] = [{'format': 'portableExe', 'rid': rid, 'include': []}]
        config.write_text(json.dumps(recipe), encoding='utf-8')
        run(cli, 'check', '--config', config, '--ci', cwd=base)
        result, = json.loads(run(cli, 'build', '--config', config, '--output', base / 'single',
                                 '--ci', '--json', cwd=base))
        exe = standalone_exe(base, result, 'singleFile')
        assert run(exe, cwd=base) == 'Kapsel smoke OK'
        print('Single-file build and launch passed:', platform.system(), result['target'])
        other = 'arm64' if rid == 'win-x64' else 'x64'
        blocked = subprocess.run([cli, 'doctor', '--config', multi, '--arch', other, '--mode', 'nativeAot',
                                  '--executor', 'local', '--json'], cwd=base, capture_output=True)
        assert blocked.returncode == 2
        item, = json.loads(blocked.stdout)['targets']
        assert not item['ready'] and not item['route']['canBuildLocally']

    if native_aot:
        # Exercise the same runner-local mode override that a remote dispatch uses.
        fmt = 'portableExe' if windows else 'app' if mac else 'tarGz'
        recipe['targets'] = [{'format': fmt, 'rid': target['rid'], 'include': []}]
        config.write_text(json.dumps(recipe), encoding='utf-8')
        env = {**os.environ, 'KAPSEL_CI_MODE': 'nativeAot'}
        if windows:
            probe = subprocess.run([cli, 'doctor', '--config', config, '--ci', '--json'], cwd=base,
                                   stdout=subprocess.PIPE, env=env)
            report = json.loads(probe.stdout)
            assert probe.returncode == 0 and report['ready'], report
            arch = report['architecture']
            assert {'msvc-' + arch, 'win-sdk-' + arch} <= set(report['targets'][0]['tools'])
        proc = subprocess.run([cli, 'build', '--config', config, '--output', base / 'aot',
                               '--executor', 'local', '--ci', '--json'], cwd=base, check=True,
                              stdout=subprocess.PIPE, env=env)
        result, = json.loads(proc.stdout)
        root = pathlib.Path(result['directory'])
        manifest = json.loads((root / 'manifest.json').read_text(encoding='utf-8'))
        assert manifest['mode'] == 'nativeAot' and result['route']['executor'] == 'local'
        if windows:
            exe = standalone_exe(base, result, 'nativeAot')
        elif mac:
            bundle, = root.glob('*.app')
            run('codesign', '--verify', '--deep', '--strict', bundle)
            exe = bundle / 'Contents' / 'MacOS' / 'Hello'
        else:
            with tarfile.open(root / manifest['files'][0]['name']) as tar:
                tar.extractall(base / 'aot-unpacked', filter='data')
            root = base / 'aot-unpacked'
            exe = root / 'Hello'
        assert not any(p.suffix in ('.dSYM', '.dbg', '.pdb') for p in root.rglob('*'))
        assert run(exe, cwd=base) == 'Kapsel NativeAOT OK'
        print('NativeAOT build and launch passed:', platform.system(), result['target'])

    if mac:
        # Cross-publish on the actual macOS runner and check the PE container,
        # independent EXE packaging and retained Linux executable bits without
        # attempting to run binaries for a foreign operating system.
        for rid, format_name, include in [(r, f, inc) for r in ['win-x64', 'win-arm64']
                                         for f, inc in [('portableExe', []), ('portableZip', ['help'])]]:
            recipe['targets'] = [{'format': format_name, 'rid': rid, 'include': include}]
            config.write_text(json.dumps(recipe), encoding='utf-8')
            output = base / (rid + '-' + format_name)
            blocked = subprocess.run([cli, 'build', '--config', config, '--output', output,
                                      '--mode', 'nativeAot', '--executor', 'local', '--json'],
                                     cwd=base, text=True, capture_output=True)
            assert blocked.returncode == 2 and not output.exists()
            plan, = json.loads(blocked.stdout)
            assert not plan['ready'] and plan['route']['mode'] == 'nativeAot' and not plan['route']['canBuildLocally']
            result, = json.loads(run(cli, 'build', '--config', config, '--output', output, '--json', cwd=base))
            expected_mode = 'singleFile' if format_name == 'portableExe' else 'selfContained'
            package = single_artifact(result, expected_mode)
            if format_name == 'portableExe':
                assert package.suffix.lower() == '.exe'
                exe = package
            else:
                unpack = output / 'unpacked'
                shutil.unpack_archive(package, unpack)
                exe = unpack / 'Hello.exe'
                assert (unpack / 'help' / 'readme.txt').read_text(encoding='utf-8') == 'Offline help'
            verify_pe(exe, rid)
        print('macOS -> Windows x64/ARM64 EXE and ZIP cross-publish passed')

        recipe['targets'] = [{'format': 'tarGz', 'rid': rid, 'include': ['help']} for rid in ['linux-x64', 'linux-arm64']]
        config.write_text(json.dumps(recipe), encoding='utf-8')
        results = json.loads(run(cli, 'build', '--config', config, '--output', base / 'linux-cross', '--json', cwd=base))
        assert len(results) == 2
        for result in results:
            root = pathlib.Path(result['directory'])
            with tarfile.open(root / result['files'][0]['name']) as archive:
                apphost = archive.getmember('Hello')
                assert apphost.mode & stat.S_IXUSR
                header = archive.extractfile(apphost).read(20)
                assert header[:4] == b'\x7fELF'
                assert struct.unpack('<H', header[18:])[0] == (183 if 'arm64' in result['target'] else 62)
        print('macOS -> Linux x64/ARM64 ELF and executable mode passed')
        universal(base, cli, config, recipe, native_aot, intel)
        mac_delivery(base, cli, config, recipe, target['rid'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--cli-package', type=pathlib.Path, help='Use a trusted Kapsel.Cli.<version>.nupkg without a source checkout')
    parser.add_argument('--native-aot', action='store_true', help='Also publish and run a NativeAOT app (requires the native toolchain)')
    parser.add_argument('--intel', action='store_true', help='Also run the Intel slices on Mac (requires Intel or Rosetta)')
    args = parser.parse_args()
    if args.cli_package and (not args.cli_package.is_file() or not args.cli_package.match('Kapsel.Cli.*.nupkg')):
        parser.error('--cli-package requires an existing Kapsel.Cli.<version>.nupkg file')
    with tempfile.TemporaryDirectory(prefix='kapsel-build-') as temp:
        test(pathlib.Path(temp).resolve(), args.native_aot, args.intel, args.cli_package)
