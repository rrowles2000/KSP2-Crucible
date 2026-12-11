#!/usr/bin/env python3
"""Writes tests/report/sample-session/ and sample-session-b/ (hand-shaped, small, per DESIGN.md's log table)."""
import os, random, json
random.seed(7)
HERE = os.path.dirname(os.path.abspath(__file__))

def write(d, name, text):
    os.makedirs(d, exist_ok=True)
    open(os.path.join(d, name), 'w').write(text)

def session(d, sid, mvid, leaky=True):
    loads = [(20, 1, 'KSC', 'MainMenu'), (62, 2, 'Flight', 'KSC'), (118, 3, 'KSC', 'Flight'), (150, 4, 'Flight', 'KSC')]
    ev = ['t_real,frame,load,game_state,kind,detail']
    perf = ['t_real,frame,load,game_state,fps,frame_ms_p50,frame_ms_p95,frame_ms_max,mono_mb,unity_mb,vram_mb,gpu_wait_ms']
    mono = 400.0
    load_no = 0
    for t in range(0, 200):
        state = 'MainMenu' if t < 20 else 'KSC'
        for (lt, n, to, fr) in loads:
            if t >= lt: state = to; load_no = n
        loading = any(lt - 6 <= t < lt for (lt, _, _, _) in loads)
        fps = random.gauss(58 if state != 'Flight' else 34, 3)
        p50 = 1000 / max(fps, 1)
        p95 = p50 * random.uniform(1.2, 1.6)
        mx = p95 * random.uniform(1.5, 3)
        if loading: fps, p50, p95, mx = 3, 300, 900, 1840 if leaky else 400
        if any(lt <= t < lt + 2 for (lt, _, _, _) in loads): mx = (1840 if leaky else 380)
        for (lt, n, to, fr) in loads:
            if t == lt: mono += 230 if leaky else 4
        perf.append(f'{t},{t*50},{load_no},{state},{fps:.1f},{p50:.2f},{p95:.2f},{mx:.1f},{mono+random.random():.1f},{1800+t:.0f},{3500+load_no*(300 if leaky else 5):.0f},{random.uniform(0,3):.1f}')
    ev.append('0.5,10,0,MainMenu,state,MainMenu')
    for (lt, n, to, fr) in loads:
        ev.append(f'{lt-6},{(lt-6)*50},{n-1},{fr},load_start,{to}')
        ev.append(f'{lt},{lt*50},{n},{to},load_end,{to}')
    ev.append('90,4500,2,Flight,mark,engines lit')
    ev.append('62,3100,2,Flight,flight,start loads save S')
    ev.append('100,5000,2,Flight,flight,end loads: 2 ok, 1 failed, 1 skipped')
    if leaky:
        ev.append('140,7000,3,KSC,part_off,Leaks: sweep disabled (more than 50 errors in 10 s)')
    write(d, 'perf.csv', '\n'.join(perf) + '\n')
    write(d, 'events.csv', '\n'.join(ev) + '\n')
    lo = ['load,to,seconds,worst_frame_first10s_ms,first_gpu_wait_ms,mono_mb_before,mono_mb_after,vram_mb_after']
    m = 400
    for (lt, n, to, fr) in loads:
        lo.append(f'{n},{to},{(11.2 if leaky else 5.1)+n*0.2:.1f},{1840 if leaky else 380},{random.randint(5,60)},{m:.0f},{m+(230 if leaky else 4):.0f},{3500+n*(300 if leaky else 5)}')
        m += 230 if leaky else 4
    write(d, 'loads.csv', '\n'.join(lo) + '\n')
    if leaky:
        write(d, 'exceptions.csv', 't_real,load,mod,type,message,first_frame_of_stack\n' + ''.join(
            f'{70+i},2,YourMod,System.NullReferenceException,Object reference not set,at YourMod.Hud.Update() in <0x1>:0\n' for i in range(8)) +
            '30,1,OtherMod,System.InvalidOperationException,"Collection was modified; enumeration operation may not execute",at OtherMod.Panel.Refresh()\n'
            '95,2,Crucible,System.ArgumentException,bad arg,at Crucible.Leaks.Sweep.Run()\n')
        write(d, 'subs.csv', 'load,mechanism,owner_kind,mod,type,handler,verdict,count\n'
            '2,message,craft,YourMod,VesselChangedMessage,OnVesselChanged,OUTLIVED,3\n'
            '3,message,craft,YourMod,VesselChangedMessage,OnVesselChanged,OUTLIVED,3\n'
            '3,message,scene,OtherMod,GameStateChanged,OnState,DOUBLE,2\n'
            '3,message,scene,game,SceneLoaded,OnLoad,dead,40\n3,message,scene,game,SceneLoaded,OnLoad,LIVE,12\n'
            '3,update,part,game,PartBehaviour,Tick,STRAY,5\n')
        write(d, 'leaks.csv', 'load,old_craft,destroyed_referenced,outlived_subs,double_subs,stray_updates,stray_inputs\n1,0,0,0,0,0,0\n2,1,120,3,0,0,0\n3,2,260,3,2,5,0\n4,3,410,3,2,5,1\n')
        write(d, 'heap-a.csv', 'kind,name,objects,bytes\nroot,static BaseGameEventObsolete.eventsByName,4129180,544971801\nroot,static I2.Loc.LocalizationManager.Sources,173993,23072721\nold,KSP.Sim.ObjectModel.VesselComponent,10,20000\nhold,Redux.Foo._cache -> VesselData,2,1\n')
        write(d, 'heap-b.csv', 'kind,name,objects,bytes\nroot,OLD: reachable only through old craft / destroyed objects,11017342,934097398\nroot,static BaseGameEventObsolete.eventsByName,4189576,554059551\nroot,static I2.Loc.LocalizationManager.Sources,173993,23072721\nold,UnityEngine.Texture2D,420,512000000\nold,KSP.Sim.ObjectModel.PartComponent,5200,18000000\nhold,YourMod.Hud._lastVessel -> VesselComponent,3,3\nhold,Redux.Foo._cache -> VesselData,9,5\nevent,KSP.Messages.MessageCenter._subs[VesselChanged],18,6\ndead,UnityEngine.GameObject,900,0\n')
        write(d, 'scripts-30s.csv', 'method,mod,self_ms,total_ms,calls_est,self_ms_per_frame,total_ms_per_frame\nYourMod.Hud:Update,YourMod,1450,1500,30,2.41,2.5\nVesselComponent:Tick,game,1140,1900,600,1.9,3.2\n[native] PhysX,engine,900,900,0,1.5,1.5\nOtherMod.Panel:Refresh,OtherMod,372,420,30,0.62,0.7\nCrucible.Recorder:Frame,Crucible,30,30,30,0.05,0.05\n')
        write(d, 'flight-loads.txt', '0.0 start loads\n10.2 load KSC ok\n40.1 expect scene==Flight FAIL got KSC\n')
        write(d, 'flight.csv', 'step,command,result,detail,seconds,flight\n1,scene ksc,ok,scene reached in 4 s,4,loads\n2,expect scene Flight,fail,got KSC after 30 s,30,loads\n3,heap a,ok,,2,loads\n4,warp 4,skip,part not installed,0,loads\n')
        write(d, 'bindings.csv', 'part,kind,name,status,found_as\nLeaks,type,KSP.Messages.MessageCenter,OK,\nLeaks,field,_subscriptions,MOVED,_subs\nRecorder,method,GPUWait,MISSING,\n')
    else:
        write(d, 'exceptions.csv', 't_real,load,mod,type,message,first_frame_of_stack\n')
        write(d, 'subs.csv', 'load,mechanism,owner_kind,mod,type,handler,verdict,count\n3,message,scene,game,SceneLoaded,OnLoad,dead,40\n')
        write(d, 'leaks.csv', 'load,old_craft,destroyed_referenced,outlived_subs,double_subs,stray_updates,stray_inputs\n1,0,0,0,0,0,0\n2,0,0,0,0,0,0\n')
        write(d, 'bindings.csv', 'part,kind,name,status,found_as\nLeaks,type,KSP.Messages.MessageCenter,OK,\n')
    sj = {'id': sid, 'started': '2026-12-11T10:00:00Z', 'ended': '2026-12-11T10:03:20Z', 'clean_exit': leaky is False or True,
          'versions': {'redux': '0.2.9', 'channel': 'stable', 'unity': '6000.4.1f1', 'game_assembly_mvid': mvid, 'game_assembly_sha256': 'a1b2c3d4e5f6', 'crucible': '0.1.0', 'os': 'Linux'},
          'mods': [{'name': 'YourMod', 'version': '1.2.0'}, {'name': 'OtherMod', 'version': '0.9'}, {'name': 'Crucible', 'version': '0.1.0'}],
          'settings_changed': {'recorder.sampler.enabled': 'true'}}
    write(d, 'session.json', json.dumps(sj, indent=1))

session(os.path.join(HERE, 'sample-session'), '20261211-100000', 'c0ffee11-aaaa', True)
session(os.path.join(HERE, 'sample-session-b'), '20261210-090000', 'c0ffee11-aaaa', False)
