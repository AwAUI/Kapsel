"""Opt-in Windows test. Installs and removes a unique, current-user fixture (not Kapsel)."""

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid
import winreg

from package_smoke import run, single_artifact


QUIET = ['/VERYSILENT', '/SUPPRESSMSGBOXES', '/SP-', '/NORESTART']


def shell(script, **values):
    return subprocess.check_output(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command',
                                    '[Console]::OutputEncoding=[Text.Encoding]::UTF8; ' + script],
                                   encoding='utf-8-sig', env={**os.environ, **values}, timeout=30).strip()


def registered(app_id):
    uninstall = r'Software\Microsoft\Windows\CurrentVersion\Uninstall'
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, uninstall + '\\' + app_id + '_is1') as key:
            return winreg.QueryValueEx(key, 'DisplayVersion')[0]
    except FileNotFoundError:
        return None


def scenario(folder, recipe, installer, update, preset, help_selected, shortcut):
    name = recipe['product']['name']
    app_id = recipe['targets'][0]['appId']
    dest = folder / '安装 目录'
    desktop = Path(shell("[Environment]::GetFolderPath('DesktopDirectory')"))
    link = desktop / (name + '.lnk')
    programs = Path(shell("[Environment]::GetFolderPath('Programs')"))
    start = programs / (name + '.lnk')
    if not desktop.is_dir() or not programs.is_dir() or start.exists() or link.exists() or dest.exists() or registered(app_id):
        raise RuntimeError('Test desktop unavailable or fixture already exists')
    exe = dest / 'Hello.exe'
    uninstaller = dest / 'unins000.exe'
    doc = dest / 'my-notes.txt'
    options = [] if preset is None else ['/TYPE=' + preset, '/TASKS=' + ('desktopicon' if shortcut else '')]

    def check(version):
        assert registered(app_id) == version
        assert run(exe, cwd=dest) == 'Kapsel OK ' + version
        assert (dest / 'help' / 'readme.txt').is_file() == help_selected
        assert (dest / 'required' / 'data.txt').is_file()
        assert not (dest / 'optional').exists()
        assert link.is_file() == shortcut
        for icon in ([start, link] if shortcut else [start]):
            # Compare inside PowerShell.  Returning a path containing Chinese
            # characters through Windows PowerShell 5.1's console encoding can
            # turn non-ASCII characters into '?', even though the .lnk is valid.
            shell('''$target = (New-Object -ComObject WScript.Shell).CreateShortcut($env:KAPSEL_TEST_LINK).TargetPath
                     if (![IO.Path]::GetFullPath($target).Equals([IO.Path]::GetFullPath($env:KAPSEL_EXPECTED), [StringComparison]::OrdinalIgnoreCase)) { throw "Shortcut target mismatch" }
                     'shortcut-ok' ''', KAPSEL_TEST_LINK=str(icon), KAPSEL_EXPECTED=str(exe))

    try:
        subprocess.run([installer, *QUIET, '/DIR=' + str(dest), *options], check=True, timeout=120)
        check('1.0.0')
        doc.write_text('User data', encoding='utf-8')
        if update:
            # Keep the directory fixed to the fixture. No /TYPE or /TASKS on upgrade.
            if shortcut:
                link.unlink()  # Prove upgrade recreated it instead of observing an old link.
            subprocess.run([update, *QUIET, '/DIR=' + str(dest)], check=True, timeout=120)
            check('1.0.1')
        assert doc.read_text(encoding='utf-8') == 'User data'
    finally:
        if uninstaller.is_file():
            subprocess.run([uninstaller, *QUIET], check=True, timeout=120)
            for _ in range(60):
                if not uninstaller.exists() and not start.exists() and not link.exists() and not registered(app_id):
                    break
                time.sleep(.2)
    assert not registered(app_id) and not start.exists() and not link.exists() and not exe.exists() and not uninstaller.exists()
    assert not (dest / 'help').exists() and not (dest / 'required').exists()
    assert doc.read_text(encoding='utf-8') == 'User data'
    doc.unlink()
    dest.rmdir()
    print(f'Passed: {preset or "defaults"}, help={help_selected}, shortcut={shortcut}, upgrade={bool(update)}, uninstall retained user data')


def test(cli, folder):
    name = 'KapselTest' + uuid.uuid4().hex[:12]
    (folder / 'Hello.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
        <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
        <Company>Test Studio</Company><Version>1.0.0</Version></PropertyGroup></Project>''', encoding='utf-8')
    (folder / 'Program.cs').write_text('''System.Console.WriteLine("Kapsel OK " +
        typeof(Program).Assembly.GetName().Version!.ToString(3));''', encoding='utf-8')
    for resource in ['help/readme.txt', 'required/data.txt', 'optional/data.txt']:
        path = folder / 'extras' / resource
        path.parent.mkdir(parents=True)
        path.write_text(resource, encoding='utf-8')
    config = folder / 'kapsel.json'
    run(cli, 'init', 'Hello.csproj', '--target', 'win-x64:setupExe', cwd=folder)
    recipe = json.loads(config.read_text(encoding='utf-8'))
    target, = recipe['targets']
    assert target['scope'] == 'currentUser' and target['tasks']['desktopShortcut'] == 'unselected'
    assert target['components']['help'] == 'selected'
    recipe['product']['name'] = name
    target['appId'] = 'org.example.' + name
    target['publishMode'] = 'nativeAot'
    for key, policy in [('required', 'required'), ('optional', 'unselected')]:
        recipe['components'].append(dict(id=key, name=key, source='extras/' + key, destination=key))
        target['components'][key] = policy

    def build(version):
        recipe['product']['version'] = version
        config.write_text(json.dumps(recipe, ensure_ascii=False), encoding='utf-8')
        result, = json.loads(run(cli, 'build', '--ci', '--json', cwd=folder))
        assert result['footprint']['components']['help'] == len('help/readme.txt')
        return single_artifact(result, 'nativeAot')

    config.write_text(json.dumps(recipe), encoding='utf-8')
    env = json.loads(run(cli, 'doctor', '--ci', '--json', cwd=folder))
    assert env['host'] == 'Windows' and env['architecture'] == 'x64' and env['ready']
    print('Inno Setup:', next(t.get('version') for t in env['tools'] if t['id'] == 'ISCC'))
    original = build('1.0.0')
    update = build('1.0.1')
    scenario(folder, recipe, original, None, None, True, False)
    scenario(folder, recipe, original, None, 'minimal', False, False)
    scenario(folder, recipe, original, None, 'recommended', True, True)
    scenario(folder, recipe, original, update, 'minimal', False, True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cli', required=True, type=Path, help='Path to a trusted kapsel.exe')
    parser.add_argument('--install-fixture', action='store_true', required=True, help='Allow test installation and temporary desktop shortcuts')
    args = parser.parse_args()
    if sys.platform != 'win32' or not __debug__:
        parser.error('Requires Windows and enabled Python assertions')
    with tempfile.TemporaryDirectory(prefix='kapsel-setup-') as temp:
        test(args.cli.resolve(strict=True), Path(temp).resolve())
