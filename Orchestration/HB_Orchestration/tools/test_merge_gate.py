"""merge_gate.py 시험 (임시 저장소 · 임시 상태 폴더만 씀). 사용: python -I tools/test_merge_gate.py → 마지막 줄 'ALL True'면 통과."""
import json
import os
import subprocess
import sys
import tempfile

sys.stdout.reconfigure(encoding='utf-8')
HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPTS = os.path.join(HERE, '..', 'project-files', '.claude', 'scripts')
sys.path.insert(0, SCRIPTS)
sys.dont_write_bytecode = True
from temp_tree import remove_tree  # noqa: E402

ok = True
tmp = tempfile.mkdtemp(prefix='hb-merge-gate-')
repo, state = os.path.join(tmp, 'repo'), os.path.join(tmp, 'state')
os.makedirs(repo)
env = dict(os.environ, HB_ORCH_HOOK_STATE_DIR=state)


def expect(name: str, cond: bool, detail: str = '') -> None:
    global ok
    ok &= cond
    print(('PASS' if cond else 'FAIL'), name, detail.strip()[:300])


def git(*args: str) -> str:
    r = subprocess.run(['git', '-C', repo, '-c', 'user.email=t@example.com', '-c', 'user.name=t', '-c', 'core.autocrlf=false', *args], check=True, capture_output=True)
    return r.stdout.decode('utf-8').strip()


def commit(files: dict[str, str]) -> str:
    for name, text in files.items():
        path = os.path.join(repo, name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, 'w', encoding='utf-8') as f:
            f.write(text)
    git('add', '-A')
    git('commit', '-q', '-m', 'x')
    return git('rev-parse', 'HEAD')


def check(new: str, base: str, gate: str = os.path.join(SCRIPTS, 'commit_gate.py')) -> dict:
    r = subprocess.run([sys.executable, '-I', os.path.join(HERE, 'merge_gate.py'), gate, repo, new, base], capture_output=True, env=env)
    return json.loads(r.stdout.decode('utf-8').splitlines()[-1])


def config(code: str) -> str:
    return json.dumps({'suites': [{'name': 'app', 'paths': ['src/'], 'run': [[sys.executable, '-I', '-c', code]]}]})


try:
    git('init', '-q')
    first = commit({'src/a.txt': '1'})
    none = commit({'src/a.txt': '2'})
    r = check(none, first)
    expect('시험 설정이 없으면 거절', r['state'] == 'refused' and 'commit-gate.json' in r['detail'], str(r))

    # 돌 때마다 한 줄씩 남겨 몇 번 돌았는지 본다. src/bad가 있으면 실패한다.
    log = os.path.join(tmp, 'runs.txt').replace(os.sep, '/')
    base = commit({'commit-gate.json': config(f"import os; open({log!r}, 'a').write('x'); print('FAIL 여기'); raise SystemExit(os.path.exists('src/bad'))")})
    runs = lambda: os.path.getsize(log) if os.path.exists(log) else 0

    good = commit({'src/b.txt': '1', 'README.md': 'r'})
    r = check(good, base)
    expect('통과', r == {'state': 'passed', 'detail': '', 'suites': ['app']} and runs() == 1, str(r))
    again = git('commit-tree', f'{good}^{{tree}}', '-p', base, '-m', '같은 내용')
    r = check(again, base)
    expect('같은 내용은 다시 돌리지 않음', r['state'] == 'passed' and runs() == 1, f'{r} {runs()}')

    docs = commit({'docs/x.md': 'd'})
    r = check(docs, good)
    expect('문서만이면 시험 없이 통과', r == {'state': 'passed', 'detail': '', 'suites': []} and runs() == 1, str(r))

    loose = commit({'other/z.txt': 'z', 'src/c.txt': '1'})
    r = check(loose, docs)
    expect('시험에 안 걸리는 파일은 거절', r['state'] == 'refused' and 'other/z.txt' in r['detail'] and 'src/c.txt' not in r['detail'], str(r))

    bad = commit({'src/bad': '1'})
    r = check(bad, loose)
    expect('시험 실패', r['state'] == 'failed' and 'FAIL 여기' in r['detail'] and runs() == 2, str(r))

    # 커밋 훅이 남긴 통과 기록을 그대로 쓴다 — 열쇠 모양이 갈라지면 여기서 드러난다
    git('rm', '-q', 'src/bad')
    hooked = commit({'src/d.txt': '1'})
    hook = {'hook_event_name': 'PostToolUse', 'session_id': 's', 'tool_name': 'Bash', 'tool_input': {'command': 'git commit -m x'}, 'cwd': repo}
    subprocess.run([sys.executable, '-I', os.path.join(SCRIPTS, 'commit_gate.py')], input=json.dumps(hook).encode('utf-8'), env=env, capture_output=True)
    before = runs()
    same = git('commit-tree', f'{hooked}^{{tree}}', '-p', bad, '-m', '합침')
    r = check(same, bad)
    expect('커밋 훅이 통과시킨 내용은 다시 돌리지 않음', before == 3 and r['state'] == 'passed' and runs() == before, f'{r} {before} {runs()}')

    r = check(hooked, bad, os.path.join(tmp, 'none.py'))
    expect('커밋 시험 스크립트가 없으면 거절', r['state'] == 'refused' and 'FileNotFoundError' in r['detail'], str(r))
finally:
    remove_tree(tmp)

print('ALL', ok)
sys.exit(0 if ok else 1)
