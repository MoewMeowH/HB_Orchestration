"""합칠 커밋의 시험 (HB_Chat이 작업방 브랜치를 main에 옮기기 전에 부른다). 커밋 시험 훅(commit_gate.py)의 실행기 · 잠금 · 통과 기록을 그대로 쓴다 —
이 PC에서 한 번에 하나만 돌고, 같은 내용이 이미 통과했으면 다시 돌리지 않고, 결과가 남아 push_guard도 본다.

python -I merge_gate.py <작업 폴더의 commit_gate.py> <저장소 폴더> <합친 커밋> <앞 main 커밋>

stdout 마지막 줄에 JSON 한 줄: {"state": "passed" · "failed" · "refused", "detail": 까닭이나 실패한 줄, "suites": [돌린 스위트]}.
refused는 시험으로 확인할 수 없다는 뜻이다: commit-gate.json이 없거나, 어느 스위트에도 걸리지 않는 파일(.md 빼고)이 바뀌었거나, 시험이 끝나지 못했다.
<저장소 폴더>는 아무도 커밋하지 않을 워크트리를 준다 — 같은 폴더에서 커밋이 이어지면 훅이 기다리던 시험을 그 커밋으로 넘긴다.
"""
import hashlib
import importlib.util
import json
import sys

sys.dont_write_bytecode = True


def load_gate(path: str):
    spec = importlib.util.spec_from_file_location('commit_gate', path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def check(gate, top: str, commit: str, base: str) -> dict:
    files = [f for f in gate.git(top, 'diff', '--name-only', '--no-renames', '-z', base, commit).split('\0') if f]
    suites = gate.load_suites(top, commit)
    if not suites:
        return refused('시험 설정(commit-gate.json)이 없는 저장소')
    loose = [f for f in files if not f.lower().endswith('.md') and not any(gate.touches(s, [f]) for s in suites.values())]
    if loose:
        return refused('어느 시험에도 걸리지 않는 파일을 고침: ' + ', '.join(loose[:10]) + (f' 외 {len(loose) - 10}개' if len(loose) > 10 else ''))
    picked = [n for n, s in suites.items() if gate.touches(s, files)]
    if not picked:
        return {'state': 'passed', 'detail': '', 'suites': []}  # 문서만 바뀜
    tree, passed = gate.git(top, 'rev-parse', f'{commit}^{{tree}}').strip(), gate.load_passed()
    todo = {}
    for n in picked:  # 열쇠 모양은 commit_gate.start와 같아야 통과 기록을 함께 쓴다 (test_merge_gate가 본다)
        key = hashlib.sha256((tree + '|' + json.dumps(suites[n], sort_keys=True)).encode('utf-8')).hexdigest()[:24]
        todo[n] = {'state': 'passed' if key in passed else 'waiting', 'key': key, 'run': suites[n].get('run') or [], 'detail': ''}
    waiting = any(s['state'] == 'waiting' for s in todo.values())
    gate.save({'commit': commit, 'top': top, 'session': '', 'state': 'waiting' if waiting else 'passed', 'suites': todo})
    if waiting:
        gate.run(commit)
    result = gate.load(commit)
    if result is None or result['state'] not in ('passed', 'failed'):
        return refused('시험이 끝나지 못함')
    bad = [f"{n}: {s['detail']}" for n, s in result['suites'].items() if s['state'] != 'passed']
    return {'state': 'failed' if bad else 'passed', 'detail': '\n'.join(bad), 'suites': picked}


def refused(why: str) -> dict:
    return {'state': 'refused', 'detail': why, 'suites': []}


def main() -> int:
    sys.stdout.reconfigure(encoding='utf-8')
    try:
        result = check(load_gate(sys.argv[1]), *sys.argv[2:5])
    except Exception as ex:
        result = refused(f'시험을 돌리지 못함 ({type(ex).__name__}: {ex})')
    print(json.dumps(result, ensure_ascii=False))
    return 0


if __name__ == '__main__':
    sys.exit(main())
