#!/usr/bin/env python3
"""Local client for the Radiance desktop plugin."""
import fcntl
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parent
LIVE = Path.home()/'.local/share/Steam/steamapps/common/FlightOfNova/BepInEx/RadianceLive'


def compile_shader():
    with tempfile.TemporaryDirectory() as folder:
        work = Path(folder)
        for name in ('compile.exe', 'Bloom.hlsl', 'SolarFlare.hlsl'):
            shutil.copy2(ROOT/'Shaders'/name, work/name)
        env = dict(os.environ, WINEDEBUG='-all')
        env.setdefault('WINEPREFIX', '/tmp/fo-atm/prefix' if Path('/tmp/fo-atm/prefix').is_dir()
                       else str(Path.home()/'.cache/radiance-compiler'))
        subprocess.run(['wine', 'compile.exe'], cwd=work, env=env, check=True, timeout=90)
        header = (work/'bytecode.h').read_text()
        data = bytes(map(int, re.findall(r'\d+', header.split(' unifiedPS[]={')[1].split('}')[0])))
        if data[:4] != b'DXBC' or int.from_bytes(data[24:28], 'little') != len(data):
            raise ValueError('Invalid compiled shader')
        return data


def request(session, command, shader=None):
    key = uuid.uuid4().hex
    slot = LIVE/'command'
    reply = LIVE/(key+'.reply')
    temp = LIVE/(key+'.tmp')
    program = LIVE/(key+'.dxbc')
    if (LIVE/'session').read_text().strip() != session:
        raise RuntimeError('Game restarted')
    if shader:
        program.write_bytes(shader)
    payload = f'{session} {key} {command}'
    try:
        temp.write_text(payload)
        temp.replace(slot)
        end = time.monotonic() + (45 if command.startswith('perf ') else 12)
        while not reply.exists():
            if time.monotonic() >= end:
                raise TimeoutError(f'No response to {command}. Check the game is running and rendering.')
            time.sleep(.025)
        result = reply.read_text().strip()
        if not result.startswith('OK '):
            raise RuntimeError(result)
        if command == 'capture' or command.split()[0] == 'disks':
            shot = LIVE/(key+'.png')
            print(shot, flush=True)
            shot.with_suffix('.txt').write_text(result+'\n')
        print(result, flush=True)
        return dict(item.split('=',1) for item in result.split() if '=' in item)
    finally:
        try:
            if slot.read_text() == payload:
                slot.unlink(missing_ok=True)
        except FileNotFoundError:
            pass
        for file in (reply, temp, program):
            file.unlink(missing_ok=True)


def lighting_comparison(send, state):
    from contextlib import ExitStack
    if state.get('skyprobe') != 'True' or state.get('view') != '0':
        raise RuntimeError('Requires a local N31 sky probe in normal view on Radiance 0.49.1 or newer.')
    with ExitStack() as cleanup:
        if state['paused'] == 'False':
            send('pause 1')
            cleanup.callback(send, 'pause 0')
        if state['held'] == 'False':
            send('hold 1')
            cleanup.callback(send, 'hold 0')
        for key in ('skyfill', 'shine'):
            cleanup.callback(send, key+' '+state[key])
        gain = send('status')['scale']
        for sky, shine in ('00', '10', '11', '01'):
            send('skyfill '+sky)
            send('shine '+shine)
            shot = send('capture')
            if (shot['skyprobe'] != 'True' or shot['scale'] != gain or
                    shot['skyfill'] != sky or shot['shine'] != shine or shot['paused'] != 'True'):
                raise RuntimeError('Lighting state, pause or exposure changed during comparison.')
            if shine == '1' and shot['shineActive'] != 'True':
                print('Planetshine suppressed by configuration or diagnostics.', file=sys.stderr)


def main(args):
    if not args or args[0] in ('-h','--help'):
        print('status | solar | capture | perf FRAMES | hold 0/1 | ev STOPS | gaincap 0.01..16 | glint 0..1 | scatter GAIN | view 0..8')
        print('bloom [0/1/reset] | bloomintensity [0..2/reset] | bloomthreshold [0..4/reset] | glare [0..3/reset]')
        print('survey | bodies | where | goto BODY LAT LON KM HEADING ELEVATION [ROLL]')
        print('regolith 0/1 | surge 0..1 | phase ASH/TOS DEGREES RADII | phases [RADII]')
        print("twilight 0/1 | compare original and shared Telios twilight lighting")
        print('skyfill 0/1 | skystrength 0..1 | daymeter 0..1 | shine 0/1 | bounce [all/off/N31/ASH/TOS] | lighting')
        print('move RIGHT UP FORWARD | turn PITCH YAW ROLL | mark NAME | recall NAME')
        print('pause 0/1 | clean 0/1 | flight | ship BODY LAT LON KM HEADING orbit/rest | return')
        print('camera lock/off | camera PITCH YAW ROLL | altitude KM BEARING ELEVATION')
        print('mode stock/baseline/unified | reload | revert | reset | compare | sweep [KM ...]')
        return
    shader = compile_shader() if args == ['reload'] else None
    if not (LIVE/'session').is_file():
        raise RuntimeError('Start Flight of Nova with Radiance 0.45.0 or newer first.')
    with (LIVE/'client.lock').open('a') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        session = (LIVE/'session').read_text().strip()
        def send(cmd):
            deadline = time.monotonic()+5
            while True:
                try:
                    return request(session, cmd, shader)
                except RuntimeError as error:
                    if (cmd not in ('reload', 'revert') or 'renderer inactive' not in str(error)
                            or time.monotonic()>=deadline):
                        raise
                    time.sleep(.3)
        if args[0] not in ('compare','sweep','survey','phases','lighting'):
            send(' '.join(args))
            return
        state = send('status')
        if args[0]=='lighting':
            return lighting_comparison(send, state)
        if args[0]=='phases':
            from contextlib import ExitStack
            radii = float(args[1]) if len(args)>1 else 15
            if not 2 <= radii <= 300 or 'surge' not in state:
                raise ValueError('Requires Radiance 0.46.0 and a range of 2–300 body radii.')
            if state['posed']=='True' or state['held']=='True' or state['view']!='0':
                raise RuntimeError('Release camera and exposure overrides before the phase survey.')
            with ExitStack() as cleanup:
                for key in ('paused', 'held', 'clean'):
                    if state[key]=='False':
                        cmd = {'paused':'pause', 'held':'hold', 'clean':'clean'}[key]
                        send(cmd+' 1')
                        cleanup.callback(send, cmd+' 0')
                locked = send('status')
                ev = float(locked['ev']) + math.log2(.0045/float(locked['scale']))
                if abs(ev)>5:
                    raise RuntimeError('Wait for daylight metering to settle.')
                cleanup.callback(send,'ev '+state['ev'])
                cleanup.callback(send,'camera off')
                cleanup.callback(send,'surge '+state['surge'])
                send(f'ev {ev:.6f}')
                for body in ('ASH','TOS'):
                    for angle in (0,1,2,4,5,10,30,90):
                        send(f'phase {body} {angle} {radii}')
                        for toggle in (0,1):
                            print(f'{body} {angle} degrees, surge {toggle}',flush=True)
                            send(f'surge {toggle}')
                            shot=send('capture')
                            if shot['posed']!='True' or abs(float(shot[body.lower()].split('/')[0])-angle)>.05:
                                raise RuntimeError('Unexpected phase or missing body.')
            return
        if state.get('air')!='True' or state.get('unified')!='True':
            raise RuntimeError('Unified N31 must be visible.')
        if args[0]=='survey':
            if state['posed']!='False' or state.get('survey')!='1':
                raise RuntimeError('Start survey with camera off on Radiance 0.45.0 or newer.')
            from contextlib import ExitStack
            with ExitStack() as cleanup:
                cleanup.callback(send, 'view '+state['view'])
                send('view 8')
                if state['held']=='False':
                    locked = send('status')
                    ev = float(locked['ev']) + math.log2(.0065 / float(locked['scale']))
                    if abs(ev)>5:
                        raise RuntimeError('Daylight gain outside EV range. Wait for the meter to settle.')
                    cleanup.callback(send, 'ev '+state['ev'])
                    send(f'ev {ev:.5f}')
                if state['clean']=='False':
                    cleanup.callback(send, 'clean 0')
                    send('clean 1')
                cleanup.callback(send, 'camera off')
                for pose in ('0 noon 185 90 -14', '0 sunset 185 270 -19',
                             '45 sunrise 760 0 -27', '0 sunset 15000 0 -90'):
                    send('goto N31 '+pose)
                    send('where')
                    result = send('capture')
                    if result['posed']!='True' or result['air']!='True' or result['view']!='8':
                        raise RuntimeError('Survey camera or atmosphere unavailable')
            return
        sweep = args[0]=='sweep'
        if sweep and (state['body']!='N31' or state['posed']=='True'):
            raise RuntimeError('Start the sweep at N31 with camera off.')
        # Nonzero diagnostic modes hold gain without changing a manual hold.
        lock_camera = not sweep and state['posed']=='False'
        if lock_camera:
            send('camera lock')
        try:
            if sweep:
                send('view 8')
                for height in map(float,args[1:] or [1,6,12,25,100,180,760]):
                    if not 0 <= height <= 5000:
                        raise ValueError('Altitude must be 0 to 5000 km')
                    dip = math.degrees(math.acos(6360/(6360+height)))
                    send(f'altitude {height} 90 {-dip:.4f}')
                    result = send('capture')
                    if result['posed']!='True' or result['air']!='True' or result['view']!='8':
                        raise RuntimeError('Camera or atmosphere became unavailable')
            else:
                for view in (8,7,1,2,3,4,5,6):
                    send(f'view {view}')
                    result = send('capture')
                    if result['view']!=str(view) or result['air']!='True':
                        raise RuntimeError('N31 pass changed during comparison')
        finally:
            try:
                if sweep or lock_camera:
                    send('camera off')
            finally:
                send('view '+state['view'])


if __name__ == '__main__':
    try:
        main(sys.argv[1:])
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
