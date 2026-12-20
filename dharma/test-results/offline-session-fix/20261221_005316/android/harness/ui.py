import subprocess, re, time, os, urllib.request, html, xml.etree.ElementTree as ET
ADB=r"C:\dharma-android\sdk\platform-tools\adb.exe"; PKG="com.ravilad.dharmamobile"
EV=open("evdir").read().strip().replace("/c/","C:/",1)+"/android"; results=[]
def adb(*a, raw=False, t=60):
    r=subprocess.run([ADB,"-s","emulator-5554",*a],capture_output=True,timeout=t); return r.stdout if raw else r.stdout.decode("utf-8","replace")
def sh(c,t=60): return adb("shell",c,t=t)
def nodes():
    for _ in range(6):
        sh("rm -f /sdcard/u.xml; uiautomator dump /sdcard/u.xml"); x=adb("exec-out","cat","/sdcard/u.xml")
        try: root=ET.fromstring(x)
        except ET.ParseError: time.sleep(.5); continue
        out=[]
        for n in root.iter("node"):
            b=list(map(int,re.findall(r"\d+",n.get("bounds")))); out.append(dict(id=n.get("resource-id").split("/")[-1],text=n.get("text"),desc=n.get("content-desc"),b=b,enabled=n.get("enabled")=="true",sel=n.get("selected")=="true",cls=n.get("class"),pkg=n.get("package")))
        return out
    return []
def match(n,q):
    k,v=q.split(":",1)
    if k=="~": k="has"
    return n["b"][2]>n["b"][0] and n["b"][3]>n["b"][1] and (n["id"]==v if k=="id" else n["id"].startswith(v) if k=="id^" else (v==n["text"] or v==n["desc"]) if k=="t" else (v in n["text"] or v in n["desc"]))
def find(q,ns=None): return next((n for n in (ns if ns is not None else nodes()) if match(n,q)),None)
def wait(q,t=75):
    e=time.time()+t
    while time.time()<e:
        n=find(q)
        if n: return n
        time.sleep(.4)
    shot("failure-"+re.sub(r"\W+","-",q)); raise Exception("not found: "+q+" | on screen: "+"; ".join(sorted({(n['text'] or n['desc'])[:40] for n in nodes() if n['text'] or n['desc']}))[:900])
def gone(q,t=20):
    e=time.time()+t
    while time.time()<e:
        if not find(q): return True
        time.sleep(.4)
    return False
def swipe(up=True): sh("input swipe 540 %d 540 %d 350"%((1600,800) if up else (800,1600))); time.sleep(.7)
def scroll_to(q,n=8,up=True):
    for _ in range(n):
        x=find(q)
        if x and 150<(x["b"][1]+x["b"][3])/2<2050 and x["b"][3]-x["b"][1]>20: return x
        swipe(up)
    return wait(q,3)
def tap(q,t=75,double=False):
    n=wait(q,t); x=(n["b"][0]+n["b"][2])//2; y=(n["b"][1]+n["b"][3])//2
    sh(f"input tap {x} {y}"+(f" & input tap {x} {y}; wait" if double else "")); time.sleep(.5); return n
def keyboard(): return "mInputShown=true" in sh("dumpsys input_method")
def type_(q,text,clear=False):
    tap(q); 
    if clear: sh("input keyevent KEYCODE_MOVE_END; "+"input keyevent "+" ".join(["KEYCODE_DEL"]*clear))
    sh("input text '"+text.replace(" ","%s")+"'"); time.sleep(.2)
def hide():
    if keyboard(): sh("input keyevent 4"); time.sleep(.6)
def back(): sh("input keyevent 4"); time.sleep(.9)
def shot(name):
    time.sleep(.5); open(f"{EV}/screenshots/{name}.png","wb").write(adb("exec-out","screencap","-p",raw=True))
def check(name,ok,info=""):
    l=("ok    " if ok else "FAIL  ")+name+(f"  [{info}]" if info!="" else ""); results.append(l); print(l,flush=True)
def proxy(p): urllib.request.urlopen("http://127.0.0.1:5097/"+p).read()
def log(): return open("server.log",encoding="utf-8").read().splitlines() if os.path.exists("server.log") else []
def start(): sh(f"am start -n {PKG}/.MainActivity"); time.sleep(1.5)
def stop(): sh(f"am force-stop {PKG}"); time.sleep(.5)
def net(on): sh("svc wifi %s; svc data %s"%((("enable",)*2) if on else (("disable",)*2))); time.sleep(6 if on else 2)
def db(q): return subprocess.run(["docker","exec","dharma-test-mysql-1","mysql","-uroot","-p***","-N",dict(l.split("=") for l in open("env").read().split())["DB"],"-e",q],capture_output=True,text=True).stdout.strip()
def otp(phone):
    for _ in range(40):
        m=re.findall(r"code for \+91"+phone+r": (\d+)",open("customer.log",encoding="utf-8",errors="replace").read())
        if m: return m[-1]
        time.sleep(.3)
def finish(name): open(f"{EV}/{name}.txt","w",encoding="utf-8").write("\n".join(results)+f"\n\n{sum(r.startswith('ok') for r in results)} passed, {sum(r.startswith('FAIL') for r in results)} failed\n"); print(sum(r.startswith('FAIL') for r in results),"failed")
def enter_code(c,clear=0):
    n=wait("id:verify-submit-button"); time.sleep(.8)
    if not keyboard(): sh(f"input tap 170 {n['b'][1]-115}"); time.sleep(1)
    k=keyboard()
    if clear: sh("input keyevent "+" ".join(["KEYCODE_DEL"]*clear))
    sh("input text "+c); time.sleep(.3); return k
def request_code(phone):
    n=len(re.findall(r"code for \+91"+phone,open("customer.log",encoding="utf-8",errors="replace").read())); hide(); tap("id:otp-button"); wait("id:verify-submit-button")
    for _ in range(40):
        m=re.findall(r"code for \+91"+phone+r": (\d+)",open("customer.log",encoding="utf-8",errors="replace").read())
        if len(m)>n: return m[-1]
        time.sleep(.3)
    raise Exception("no code")
def login(phone): c=request_code(phone); enter_code(c); hide(); tap("id:verify-submit-button"); wait("id:tab-home",30); time.sleep(1.5)
