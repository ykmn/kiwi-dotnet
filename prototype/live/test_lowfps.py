import json, pathlib, socket, subprocess, tempfile, time
exe=pathlib.Path(__file__).with_name('LiveTransport.exe')
with tempfile.TemporaryDirectory(prefix='kiwi-lowfps-') as name:
    root=pathlib.Path(name); q=root/'queue'; store=root/'store'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0)); port=sock.getsockname()[1]
    srv=subprocess.Popen([str(exe),'serve','127.0.0.1',str(port),str(store)],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    try:
        time.sleep(.5)
        result=subprocess.run([str(exe),'record','synthetic','0.2','86400','127.0.0.1',str(port),str(q),'12'],capture_output=True,text=True,timeout=35)
        assert result.returncode==0,(result.stdout,result.stderr)
        result=subprocess.run([str(exe),'drain','127.0.0.1',str(port),str(q),'10'],capture_output=True,text=True,timeout=30)
        assert result.returncode==0,(result.stdout,result.stderr)
        files=list(store.glob('*.mkv')); assert len(files)==1,files
        probe=subprocess.run(['ffprobe','-v','error','-select_streams','v:0','-show_entries','stream=avg_frame_rate:frame=best_effort_timestamp_time','-of','json',str(files[0])],capture_output=True,text=True,check=True)
        data=json.loads(probe.stdout); pts=[float(f['best_effort_timestamp_time']) for f in data['frames']]
        assert data['streams'][0]['avg_frame_rate']=='1/5' and len(pts)>=2,(data,pts)
        assert all(abs((b-a)-5)<.01 for a,b in zip(pts,pts[1:])),pts
        print('PASS: 0.2 fps, five-second timestamps, decodable MKV')
    finally:
        srv.terminate(); srv.wait(timeout=5)
