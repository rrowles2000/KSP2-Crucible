# Recorder file formats

Every file is in `logs/<session>/`. CSV: one header row, '.' decimals, empty cell = not available. `t_real` is seconds since the game started
(the same clock in every file), `load` is the scene-load counter (0 before the first load finished), `game_state` is the game's state name.
Column names follow common per-second frame-time CSV conventions (`fps`, `frame_ms_p50`, ...).

## perf.csv - one row per second (key `recorder.perf.enabled`)
- `t_real`, `load`, `game_state` - when, and in which load / state.
- `frames` - frames drawn in this second. `fps` - frames per real second.
- `ft_avg_ms`, `ft_p50_ms`, `ft_p95_ms`, `ft_p99_ms`, `ft_max_ms` - frame time (ms): average, median, 95th / 99th percentile, worst.
- `frame_ms_p50`, `frame_ms_p95`, `frame_ms_max` - the same as `ft_p50_ms`, `ft_p95_ms`, `ft_max_ms` (names used by the report).
- `fixed_scripts_ms` - average per frame spent in FixedUpdate scripts (the game's own simulation code).
- `physics_ms` - average per frame inside PhysX (simulate and callbacks).
- `fixed_steps` - average physics steps per frame.
- `update_ms` - average per frame from the first Update to the end of LateUpdate (all scripts).
- `render_ms` - average per frame from the end of LateUpdate to the end of the frame's rendering submission.
- `other_ms` - what is left of the frame time: present, vsync, waiting for the GPU, coroutines.
- `gpu_wait_ms` - the same figure as `other_ms`, named for what it mostly is (time the frame waited, CPU idle).
- `gpu_ms`, `cpu_main_ms`, `cpu_render_ms` - Unity's frame timings (often empty in this game build); `gpu_ms` falls back to the GPU probe when it is on.
- `setpass`, `tris`, `verts` - Unity's render counters for the latest frame. (Draw calls, batches and per-frame GC allocation were dropped: this player build has no such counters, they were always empty.)
- `gc0`, `gc1`, `gc2` - garbage collections of each generation in this second.
- `mono_mb` - managed heap in use (MB). `unity_mb` - memory Unity has allocated (MB).
- `vram_mb` - GPU memory the game uses (DXGI). `vram_budget_mb` - what the system lets it use. `tex_mb` - Unity's current texture memory (MB).
- `warp` - time-warp rate index. `body` - body the active vessel is at. `alt_m` - its altitude above sea level (m). `srf_speed` - its surface speed (m/s).
  These four are empty when there is no active vessel or the game's members cannot be found.

## hitch.csv - one row per hitch frame (key `recorder.hitch.enabled`)
A hitch is a frame longer than `recorder.hitch.ms` (50) or `recorder.hitch.factor` (2.5) times the previous second's median.
- `t_real`, `load`, `game_state` - when.
- `ft_ms` - the frame's length. `fixed_scripts_ms`, `physics_ms`, `fixed_steps`, `update_ms`, `render_ms`, `other_ms` - its breakdown, as in perf.csv but for this one frame.
- `gc0_delta` - gen-0 collections since the start of the current second.
- `alt_m`, `srf_speed` - active vessel altitude and surface speed (empty if none).

## loads.csv - one row per scene load (key `recorder.loads.enabled`)
Written `recorder.loads.window_s` (10) seconds after the load finished, or earlier if the next load starts.
- `load` - load number. `to` - the game state the load ended in.
- `seconds` - how long the load took.
- `worst_frame_first10s_ms` - the longest frame in the window after the load.
- `first_gpu_wait_ms` - average `gpu_wait_ms` over the first second after the load.
- `mono_mb_before` - managed heap when the load started. `mono_mb_after` - managed heap one second after it finished.
- `vram_mb_after` - GPU memory one second after it finished.

## scripts-LABEL.csv - one thread-sampler result ("Profile 30 s" button, or a flight)
Made only on request. The main thread is sampled `recorder.sampler.hz` times a second; each row is one method or native library.
- `method` - `Namespace.Type:Method`, or `[native] <dll>` for engine code (all methods of one library are one row).
- `mod` - the mod that owns the method (`game`, `Redux`, a mod name, ...; `engine` for native code; `?` if the type is not found).
- `self_ms` - sampled time with this as the innermost frame, over the whole run. `total_ms` - time with it anywhere on the stack (includes callees).
- `calls_est` - how many times it appeared on the stack when it had not been there in the sample before (a lower bound: short calls between samples are missed).
- `self_ms_per_frame`, `total_ms_per_frame` - the same two, divided by the frames drawn during the run.
Rows are sorted by `total_ms`, at most 600.

## gpu.csv and gpu-markers.txt - GPU probe (key `recorder.gpu_probe.enabled`, off by default)
- gpu.csv, one row per marker per second (markers under 0.005 ms are left out): `t_real`, `load`, `game_state`, `marker` (Unity profiler marker name),
  `category`, `kind` (`gpu` = GPU recorder, `cpu` = render-thread CPU time), `ms_per_frame`, `frames` (frames averaged).
- gpu-markers.txt: whether the GPU recorder is supported, then every profiler marker Unity knew at each 30 s scan (category, flags, unit, data type, name).

## census.csv - script census (key `recorder.census.enabled`, off by default)
One row per script type with per-frame messages, per scan (every `recorder.census.interval_s` while in `recorder.census.state`).
- `t_real`, `load`, `game_state` - when. `type`, `assembly`, `mod` - the script class, its assembly and owning mod.
- `count` - active enabled instances. `update`, `late`, `fixed`, `ongui` - 1 if the type has that Unity message (called every frame / step for every instance).
