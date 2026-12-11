#!/usr/bin/env python3
"""Turn existing PerfLog / KzTest data into a Crucible-format session folder, for testing the report with realistic numbers.
usage: from-perflog.py SRC OUT_DIR
  SRC = a KzTest run folder (logs/kztest/<run>/: perf-*.csv, heap-*.csv, hitch-*.csv, Player.log) or a PerfLog perf-*.csv file.
Guesses made (test data only): load = a game_state change; exception mod = first namespace of the first 'at' frame."""
import csv, glob, os, re, shutil, sys, json

def rows(path):
    return [r for r in csv.reader(open(path, newline='', encoding='utf-8', errors='replace')) if r and not r[0].startswith('#')]

src, out = sys.argv[1], sys.argv[2]
run = src if os.path.isdir(src) else os.path.dirname(os.path.abspath(src))
perf = (sorted(glob.glob(os.path.join(src, 'perf-*.csv')))[-1] if os.path.isdir(src) else src)
os.makedirs(out, exist_ok=True)
R = rows(perf); H = R[0]; ix = {n: i for i, n in enumerate(H)}
def g(r, n):
    i = ix.get(n); return r[i] if i is not None and i < len(r) else ''
o = ['t_real,frame,load,game_state,fps,frame_ms_p50,frame_ms_p95,frame_ms_max,mono_mb,unity_mb,vram_mb,gpu_wait_ms']
ev = ['t_real,frame,load,game_state,kind,detail']
loads = ['load,to,seconds,worst_frame_first10s_ms,first_gpu_wait_ms,mono_mb_before,mono_mb_after,vram_mb_after']
load = 0; prev = None; load_t0 = None; frame = 0; seg = []
pending = []  # (load, to, secs, start index)
for r in R[1:]:
    st = g(r, 'state'); t = g(r, 't_s')
    frame += int(float(g(r, 'frames') or 0))
    if prev is not None and st != prev and 'Loading' not in st:
        load += 1
        ev.append(f'{t},{frame},{load},{st},load_end,{st}')
        secs = float(t) - load_t0 if load_t0 is not None else 0
        pending.append([load, st, secs, float(t), g(r, 'mono_mb')])
    if 'Loading' in st and (prev is None or 'Loading' not in prev):
        load_t0 = float(t); ev.append(f'{t},{frame},{load},{st},load_start,{st}')
    prev = st
    o.append(','.join([t, str(frame), str(load), st, g(r, 'fps'), g(r, 'ft_p50_ms'), g(r, 'ft_p95_ms'), g(r, 'ft_max_ms'), g(r, 'mono_mb'), g(r, 'unity_mb'), '', '']))
# loads.csv: worst frame in the 10 s after each load
for l, to, secs, t0, mono in pending:
    worst = max([float(g(r, 'ft_max_ms') or 0) for r in R[1:] if t0 <= float(g(r, 't_s')) < t0 + 10] or [0])
    loads.append(f'{l},{to},{secs:.1f},{worst:.0f},,,{mono},')
open(os.path.join(out, 'perf.csv'), 'w').write('\n'.join(o) + '\n')
open(os.path.join(out, 'events.csv'), 'w').write('\n'.join(ev) + '\n')
if len(loads) > 1: open(os.path.join(out, 'loads.csv'), 'w').write('\n'.join(loads) + '\n')
for f in glob.glob(os.path.join(run, 'heap-*.csv')): shutil.copy(f, out)
for f in glob.glob(os.path.join(run, 'hitch-*.csv'))[:1]: shutil.copy(f, os.path.join(out, 'hitch.csv'))
# exceptions from Player.log (first line of each exception + first 'at' frame)
pl = os.path.join(run, 'Player.log')
if os.path.exists(pl):
    L = open(pl, errors='replace').read().splitlines(); ex = ['t_real,load,mod,type,message,first_frame_of_stack']
    for i, line in enumerate(L):
        m = re.search(r'((?:[A-Za-z_][\w]*\.)+[\w]*Exception)\b:?\s*(.*)', line)
        if not m: continue
        fr = next((x.strip() for x in L[i + 1:i + 8] if x.strip().startswith('at ')), '')
        mod = (re.match(r'at ([A-Za-z_]\w*)', fr) or [None, 'unknown'])[1]
        ex.append('0,0,%s,%s,"%s","%s"' % (mod, m.group(1), m.group(2)[:120].replace('"', "'"), fr.replace('"', "'")))
    open(os.path.join(out, 'exceptions.csv'), 'w').write('\n'.join(ex) + '\n')
u = re.search(r'unity=(\S+)', open(perf, errors='replace').readline())
json.dump({'id': os.path.basename(out), 'versions': {'unity': u.group(1) if u else '', 'crucible': 'converted'}, 'clean_exit': True}, open(os.path.join(out, 'session.json'), 'w'), indent=1)
print('wrote', out)
