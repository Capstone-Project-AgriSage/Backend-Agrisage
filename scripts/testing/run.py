"""Local test selection for the four sibling repositories. No remote operations.

Default: targeted tests for working-tree changes. Use --base for a commit range,
--paths for explicit repository-relative paths, --tier smoke/full, or --plan.
This runner deliberately cannot deploy, migrate, seed, or run provider tests.
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
from pathlib import Path
import re
import shutil
import socket
import subprocess
import sys
import time
import urllib.request

REPOS = ('Backend-Agrisage', 'Management-Webs', 'Farmer-Web', 'Farmer-Mobile')
AREAS = {
    'credit': r'credit|debt|crop.?season|paylater',
    'orders': r'order|checkout|cart|counter|delivery|deliveries|payment|payos|fulfill',
    'returns': r'return|refund|exchange|replacement',
    'inventory': r'inventory|stock|receipt|receiv|purchase|supplier|replenish|packaging|lot',
    'catalog': r'product|catalog|pricing|price|categor|unit',
    'auth': r'auth|login|register|otp|password|permission|session|identity|profile|address',
    'reports': r'report|financial|dashboard|invoice|summary',
    'advisory': r'advisory|diagnosis|disease|ai.doctor|ai.scan|crop',
    'notifications': r'notification|realtime|message|alert',
}
SHARED = re.compile(r'(^|/)(core|common|shared|helpers|utils|components/ui|data|router)(/|\.)|money|format|app\.(dart|tsx)|config|\.csproj$|\.props$|lock$|lock\.json$|package\.json$|pubspec|vite|tsconfig|theme|styles|\.css$', re.I)
DOC = re.compile(r'(^|/)(docs|artifacts|build|node_modules|\.dart_tool|__pycache__)(/|$)|(^|/)test/visual/failures/|\.md$', re.I)

def normalized(paths):
    return sorted({p.replace('\\','/').removeprefix('./') for p in paths})

def git_paths(repo, *args):
    # NUL-delimited paths also preserve spaces, Unicode and rename source paths.
    raw = subprocess.check_output(['git','-C',str(repo),*args,'-z'])
    return [p for p in raw.decode('utf-8').split('\0') if p]

def git(repo, *args):
    return subprocess.check_output(['git', '-C', str(repo), *args], text=True).strip()

def changed(repo, base=None):
    paths = git_paths(repo, 'diff', '--no-renames', '--name-only', 'HEAD')
    paths += git_paths(repo, 'ls-files', '--others', '--exclude-standard')
    if base:
        merge_base = git(repo,'merge-base',base,'HEAD')
        paths += git_paths(repo, 'diff', '--no-renames', '--name-only', merge_base, 'HEAD')
    return normalized(paths)

def select_areas(paths, patterns=None, shared=None):
    patterns = AREAS if patterns is None else patterns
    shared = SHARED if shared is None else re.compile(shared,re.I)
    code = [p for p in normalized(paths) if not DOC.search(p)]
    # Test infrastructure changes validate the selector itself; they do not
    # pretend to be application changes or rerun thousands of business tests.
    business = [p for p in code if not (p.startswith('scripts/testing/') or p.startswith('testing/') or p.startswith('.github/'))]
    if not business:
        return set(), False
    if any(shared.search(p) for p in business):
        return set(patterns), True
    areas = {a for a, pattern in patterns.items() if any(re.search(pattern, p, re.I) for p in business)}
    # One unmapped production/test file widens selection, even when another file
    # happens to match a known area. Never silently drop an unfamiliar feature.
    unknown = any(not any(re.search(pattern, p, re.I) for pattern in patterns.values()) for p in business)
    return (set(patterns), True) if unknown else (areas, False)

def propagate_backend(scopes):
    """API/domain changes affect consuming clients even with clean client trees."""
    result = {name:list(paths) for name,paths in scopes.items()}
    source = [p for p in scopes.get('Backend-Agrisage',[]) if p.startswith('src/') and not DOC.search(p)]
    if source:
        areas,wide = select_areas(source)
        dependencies = ['core/backend-contract'] if wide else ['backend-contracts/'+a for a in sorted(areas)]
        for name in REPOS[1:]:
            if name in result: result[name] = sorted(set(result[name]+dependencies))
    return result

def configuration_checks(scopes, workspace):
    affected = any(p.startswith(('scripts/testing/','testing/','.github/')) for paths in scopes.values() for p in normalized(paths) if not DOC.search(p))
    tasks = []
    if affected:
        tasks.append({'id':'selection-safety','argv':['python',str(workspace/'Backend-Agrisage/scripts/testing/test_selection.py')]})
    if any(p.startswith(('testing/','.github/')) for p in scopes.get('Farmer-Web',[]) if not DOC.search(p)):
        tasks.append({'id':'farmer-ci-safety','argv':['node',str(workspace/'Farmer-Web/testing/ci.test.mjs')]})
    return tasks

def inventory(repo, manifest):
    kind = manifest['kind']
    if kind == 'web':
        return sorted(p.relative_to(repo).as_posix() for p in (repo/'scripts').glob('test-*.mjs') if not re.search(r'real-api|test-local-', p.name))
    if kind == 'flutter':
        return sorted(p.relative_to(repo).as_posix() for p in (repo/'test').rglob('*_test.dart') if not {'visual','live'}.intersection(p.relative_to(repo/'test').parts))
    return []

def plan(repo, manifest, tier, paths):
    paths = normalized(paths)
    patterns = manifest.get('areas',AREAS)
    areas, wide = select_areas(paths,patterns,manifest.get('sharedPattern'))
    items = inventory(repo, manifest)
    if tier == 'smoke':
        selected = manifest['smoke']
    elif tier == 'full' or wide:
        selected = items
    else:
        selected = [p for p in items if any(re.search(patterns[a], p, re.I) for a in areas)]
        # Credit checkout/returns share stock/payment/order contracts.
        selected += [p for p in manifest.get('dependencies', {}).get('credit', []) if 'credit' in areas]
        selected += [p for p in manifest.get('dependencies', {}).get('returns', []) if 'returns' in areas]
    selected = sorted(set(selected))
    tasks = []
    if manifest['kind'] == 'backend':
        relevant = [p for p in paths if not DOC.search(p) and not p.startswith(('scripts/testing/','testing/','.github/'))]
        unit_only = tier=='targeted' and relevant and all(p.startswith('tests/AgriSage.UnitTests/') for p in relevant)
        integration_only = tier=='targeted' and relevant and all(p.startswith('tests/AgriSage.IntegrationTests/') for p in relevant)
        tokens = manifest['smoke'] if tier == 'smoke' else ([] if tier == 'full' or wide else sorted({t for a in areas for t in manifest['filters'][a]}))
        if tier != 'targeted' or areas:
            filt = [] if not tokens else ['--filter', '|'.join('FullyQualifiedName~'+t for t in tokens)]
            if not integration_only:
                tasks.append({'id':'unit', 'argv':['dotnet','test','tests/AgriSage.UnitTests','-c','Release','--no-restore', *filt]})
            if tier != 'smoke' and not unit_only:
                tasks.append({'id':'integration-offline', 'argv':['dotnet','test','tests/AgriSage.IntegrationTests','-c','Release','--no-restore', *filt]})
                tasks.append({'id':'database', 'blocked':'Requires an explicitly provisioned loopback test DB; run the selected integration filter with the documented Local harness. No remote DB fallback.'})
    elif manifest['kind'] == 'web':
        tasks += [{'id':Path(p).stem, 'argv':['node',p]} for p in selected]
    else:
        if tier=='targeted':
            relevant = [p for p in paths if not DOC.search(p) and not p.startswith(('testing/','.github/'))]
            if relevant and all(p.startswith(('test/','integration_test/')) and p.endswith('_test.dart') for p in relevant):
                selected = sorted(set(p for p in relevant if p.startswith('test/') and not p.startswith(('test/visual/','test/live/'))))
        if selected:
            tasks.append({'id':'widget-unit', 'argv':['flutter','test','--no-pub','--concurrency=2','--reporter=json',*selected], 'files':len(selected)})
        visual_change = any(p.startswith(('test/visual/','test/helpers/','assets/')) or (p.startswith('lib/') and (wide or re.search(r'screen|widget|theme|style',p,re.I))) for p in paths if not DOC.search(p))
        if tier == 'full' or (tier == 'targeted' and visual_change):
            shared_visual = 'test/visual/auth_screenshots_test.dart' in paths
            goldens = sorted(p.relative_to(repo).as_posix() for p in (repo/'test/visual').glob('*_test.dart') if tier == 'full' or wide or shared_visual or any(re.search(AREAS[a],p.name,re.I) for a in areas))
            if not goldens and visual_change:
                goldens = sorted(p.relative_to(repo).as_posix() for p in (repo/'test/visual').glob('*_test.dart'))
            if goldens:
                tasks.append({'id':'visual', 'argv':['flutter','test','--no-pub','--concurrency=1','--reporter=json',*goldens], 'env':{'SCREENSHOTS':'1'}, 'files':len(goldens)})
        if tier == 'full' or (tier == 'targeted' and any(p.startswith('integration_test/') for p in paths)):
            tasks.append({'id':'native', 'blocked':'Dedicated Android device, loopback API and coordinated stock/credit fixtures required; use integration_test and record each stage separately.'})
    if tier == 'full':
        tasks += [{'id':'live-provider-acceptance', 'blocked':manifest['external']}]
    return {'areas':sorted(areas), 'widened':wide, 'paths':paths, 'tasks':tasks}

def local_environment(workspace):
    env = dict(os.environ)
    # Opt-in test flags must never leak in from the caller and target user secrets.
    for key in list(env):
        if key.startswith(('AGRISAGE_', 'Database__', 'ConnectionStrings__', 'UI_SOURCE_ANCHOR')) or key in ('SCREENSHOTS','SHOTS','LIVE_API'):
            env.pop(key)
    env.update(Redis__Enabled='false', Redis__RequireLoopback='true', DOTNET_CLI_TELEMETRY_OPTOUT='1')
    sdk = workspace/'.tools/dotnet-10.0.405'
    if sdk.exists():
        env['DOTNET_ROOT'] = str(sdk)
        env['PATH'] = str(sdk)+os.pathsep+env.get('PATH','')
    env['PYTHONIOENCODING'] = 'utf-8'
    return env

def resolve_command(argv, env):
    if argv[0] == 'flutter':
        flutter = shutil.which('flutter', path=env.get('PATH'))
        if not flutter:
            raise FileNotFoundError('Flutter SDK unavailable')
        root = Path(flutter).resolve().parent.parent
        dart = root/'bin/cache/dart-sdk/bin'/('dart.exe' if os.name=='nt' else 'dart')
        env['FLUTTER_ROOT'] = str(root)
        return [str(dart), str(root/'bin/cache/flutter_tools.snapshot'), '--no-version-check', *argv[1:]]
    command = shutil.which(argv[0], path=env.get('PATH'))
    if not command:
        raise FileNotFoundError(argv[0]+' unavailable')
    return [command, *argv[1:]]

def web_environment(repo, workspace, source, env, port):
    module = env.get('UI_PLAYWRIGHT_MODULE')
    if not module:
        candidate = workspace/'.inventory-ui-tools/node_modules/playwright/index.mjs'
        if candidate.exists():
            module = str(candidate)
    for key in re.findall(r'process\.env\.([A-Z0-9_]+)', source):
        if key.endswith('PLAYWRIGHT_MODULE') and module:
            env[key] = module
        elif key.endswith('BROWSER_CHANNEL'):
            env[key] = env.get('UI_BROWSER_CHANNEL', 'chrome')
        elif key.endswith('TEST_URL'):
            env[key] = 'http://127.0.0.1:'+str(port)
    return env

def stop(process):
    if process and process.poll() is None:
        if os.name == 'nt':
            subprocess.run(['taskkill','/PID',str(process.pid),'/T','/F'],capture_output=True)
        else:
            process.terminate()
        process.wait(timeout=15)

def result_status(code, counts, structured):
    if code:
        return 'FAIL'
    if structured and not counts.get('PASS',0):
        return 'BLOCKED' if counts.get('NOT RUN',0) else 'FAIL'
    return 'PASS'

def run_task(task, repo, workspace, out, timeout, shared_port=None):
    if 'blocked' in task:
        return {**task,'status':'BLOCKED','seconds':0}
    env = local_environment(workspace)
    env.update(task.get('env', {}))
    start = time.monotonic()
    server = None
    log = out/(repo.name+'-'+task['id']+'.log')
    server_log = None
    try:
        argv = resolve_command(task['argv'], env)
        if task['argv'][0] == 'node':
            source = (repo/task['argv'][1]).read_text(encoding='utf-8')
            owns_server = bool(re.search(r'\bspawn\(',source))
            port = shared_port if not owns_server else None
            if port is None:
                with socket.socket() as s:
                    s.bind(('127.0.0.1',0)); port = s.getsockname()[1]
            web_environment(repo,workspace,source,env,port)
            # Scripts that already own Vite must not get a second server.
            if 'chromium' in source and not owns_server and shared_port is None:
                server_log = (out/(repo.name+'-'+task['id']+'-vite.log')).open('w',encoding='utf-8')
                server = subprocess.Popen(['node','node_modules/vite/bin/vite.js','--host','127.0.0.1','--port',str(port),'--strictPort'],cwd=repo,env=env,stdout=server_log,stderr=subprocess.STDOUT)
                for _ in range(100):
                    if server.poll() is not None:
                        raise RuntimeError('Vite exited before readiness')
                    try:
                        with urllib.request.urlopen('http://127.0.0.1:'+str(port),timeout=.3):
                            break
                    except OSError:
                        time.sleep(.1)
                else:
                    raise TimeoutError('Vite readiness')
        with log.open('w',encoding='utf-8') as stream:
            process = subprocess.Popen(argv,cwd=repo,env=env,stdout=stream,stderr=subprocess.STDOUT)
            try:
                code = process.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                stop(process)
                return {**task,'status':'FAIL','reason':'timeout','seconds':round(time.monotonic()-start,3),'log':str(log)}
        counts = {}
        if task['argv'][0] == 'dotnet':
            text = log.read_text(encoding='utf-8',errors='replace')
            for label,key in [('Passed','PASS'),('Failed','FAIL'),('Skipped','NOT RUN')]:
                match = re.search(label+r':\s*(\d+)',text)
                if match: counts[key] = int(match[1])
        if task['argv'][0] == 'flutter':
            events = []
            for line in log.read_text(encoding='utf-8',errors='replace').splitlines():
                try: events.append(json.loads(line))
                except ValueError: pass
            for e in events:
                if e.get('type') == 'testDone' and not e.get('hidden'):
                    key = 'NOT RUN' if e.get('skipped') else ('PASS' if e.get('result')=='success' else 'FAIL')
                    counts[key] = counts.get(key,0)+1
            if not any(e.get('type')=='done' for e in events):
                code = code or 1
        status = result_status(code,counts,task['argv'][0] in ('dotnet','flutter'))
        return {**task,'status':status,'exit':code,'seconds':round(time.monotonic()-start,3),'counts':counts,'log':str(log)}
    except (OSError, RuntimeError) as error:
        return {**task,'status':'BLOCKED','reason':str(error),'seconds':round(time.monotonic()-start,3)}
    finally:
        stop(server)
        if server_log: server_log.close()

def run_tasks(tasks, repo, workspace, out, timeout):
    # One shared Vite per repository; self-hosting scripts keep their own ports.
    shared = [t for t in tasks if t.get('argv',[None])[0]=='node'
              and 'chromium' in (repo/t['argv'][1]).read_text(encoding='utf-8')
              and not re.search(r'\bspawn\(',(repo/t['argv'][1]).read_text(encoding='utf-8'))]
    process,stream,port = None,None,None
    try:
        if shared:
            with socket.socket() as s:
                s.bind(('127.0.0.1',0)); port = s.getsockname()[1]
            stream = (out/(repo.name+'-vite.log')).open('w',encoding='utf-8')
            process = subprocess.Popen(['node','node_modules/vite/bin/vite.js','--host','127.0.0.1','--port',str(port),'--strictPort'],cwd=repo,env=local_environment(workspace),stdout=stream,stderr=subprocess.STDOUT)
            for _ in range(100):
                if process.poll() is not None: raise RuntimeError('Shared Vite exited')
                try:
                    with urllib.request.urlopen('http://127.0.0.1:'+str(port),timeout=.3): break
                except OSError: time.sleep(.1)
            else: raise TimeoutError('Shared Vite readiness')
        results = []
        for task in tasks:
            result = run_task(task,repo,workspace,out,timeout,port)
            results.append(result)
            print(repo.name,task['id'],result['status'],str(result.get('seconds',0))+'s',flush=True)
        return results
    except (OSError,RuntimeError) as error:
        return [{**t,'status':'BLOCKED','reason':str(error),'seconds':0} for t in tasks]
    finally:
        stop(process)
        if stream: stream.close()

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--workspace',type=Path,default=Path(__file__).resolve().parents[3])
    parser.add_argument('--repo',choices=(*REPOS,'all'),default='all')
    parser.add_argument('--tier',choices=('smoke','targeted','full'),default='targeted')
    parser.add_argument('--base')
    parser.add_argument('--paths',nargs='+')
    parser.add_argument('--plan',action='store_true')
    parser.add_argument('--output',type=Path)
    parser.add_argument('--timeout',type=int,default=900)
    args = parser.parse_args()
    root = args.workspace.resolve()
    out = args.output or root/'.runlogs'/('lean-'+dt.datetime.now().strftime('%Y%m%d-%H%M%S'))
    out.mkdir(parents=True,exist_ok=True)
    report = {'startedAt':dt.datetime.now().astimezone().isoformat(),'tier':args.tier,'repositories':{}}
    start = time.monotonic()
    names = REPOS if args.repo=='all' else (args.repo,)
    scopes = {name:(args.paths if args.paths is not None else changed(root/name,args.base)) for name in names}
    if args.repo=='all' and args.tier=='targeted':
        scopes = propagate_backend(scopes)
    checks = configuration_checks(scopes,root)
    report['configuration'] = [{**t,'status':'NOT RUN'} for t in checks] if args.plan else run_tasks(checks,root/'Backend-Agrisage',root,out,args.timeout)
    if args.plan:
        for task in report['configuration']:
            print('Configuration',task['id'],'NOT RUN',flush=True)
    for name in names:
        repo = root/name
        manifest = json.loads((repo/'testing/plan.json').read_text(encoding='utf-8'))
        paths = scopes[name]
        row = {'head':git(repo,'rev-parse','HEAD'), **plan(repo,manifest,args.tier,paths)}
        row['results'] = [{**t,'status':'NOT RUN'} for t in row['tasks']] if args.plan else run_tasks(row['tasks'],repo,root,out,args.timeout)
        report['repositories'][name] = row
        if args.plan:
            for task in row['results']:
                print(name,task['id'],task['status'],flush=True)
        if not row['tasks']: print(name,'NOT RUN: no affected application tests',flush=True)
    report['seconds'] = round(time.monotonic()-start,3)
    (out/'results.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    states = [x['status'] for r in report['repositories'].values() for x in r['results']] + [x['status'] for x in report['configuration']]
    print('Evidence:',out,'elapsed',report['seconds'],'s')
    return 1 if 'FAIL' in states else 2 if 'BLOCKED' in states else 0

if __name__ == '__main__':
    sys.exit(main())
