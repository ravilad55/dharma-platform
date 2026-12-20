from ui import *; import sys
P1="9311100021"
def px(p): return urllib.request.urlopen("http://127.0.0.1:5097/__"+p).read().decode()
def count(s,n0=0): return sum(s in l for l in log()[n0:])
def login_page(): return find("id:phone-input") is not None
def do_login(phone):
    wait("id:phone-input",60)
    if find("id:phone-input")["text"]!=phone: type_("id:phone-input",phone)
    login(phone)
def a():
    sh("pm clear "+PKG); sh("logcat -c"); net(True); px("ok"); start(); wait("id:onboarding-get-started-button",90); tap("id:onboarding-get-started-button")
    for _ in range(6):
        if find("id:phone-input"): break
        n=next((x for x in nodes() if x["text"] in("Next","Continue","Skip","Get Started","Login","Start")),None)
        if n: tap("t:"+n["text"])
        time.sleep(.7)
    do_login(P1); check("login with the real API",True)
    stop(); start(); wait("id:tab-home",60); check("online restart: signed in again",True)
    # 1 launch offline, reconnect without touching
    stop(); net(False); n0=len(log()); start(); wait("id:session-pending",60); time.sleep(.5); shot("01-offline-start"); check("offline start: waiting page, no login page",not login_page())
    time.sleep(20); check("still waiting after 20 s offline",find("id:session-pending") is not None and not login_page()); check("nothing reached the server",len(log())==n0)
    t=time.time(); net(True); wait("id:tab-home",90); check("the connection comes back: signed in without a touch",True,f"{time.time()-t:.0f} s after switching it on"); shot("02-after-reconnect"); check("one renewal was enough, no login",count(" 200 POST /auth/refresh",n0)==1 and count("verify-otp",n0)==0)
    tap("id:tab-orders"); time.sleep(3); tap("id:tab-cart"); time.sleep(3); check("API calls work after the reconnect",count(" 200 GET /orders",n0)>0 and count(" 200 GET /cart",n0)>0 and count(" 401 ",n0)==0)
    # 2 several offline restarts, Try Again
    net(False)
    for i in range(3): stop(); start(); wait("id:session-pending",60)
    check("three offline restarts: still waiting, never the login",not login_page()); tap("id:session-retry"); time.sleep(2); check("Try Again while offline keeps waiting",find("id:session-pending") is not None)
    # 3 background, connection on, back
    sh("input keyevent 3"); time.sleep(2); n0=len(log()); net(True); time.sleep(15); q=len(log())-n0; t=time.time(); start(); wait("id:tab-home",60); check("switched on outside the app: signed in when coming back",True,f"{time.time()-t:.0f} s, {q} requests while in the background")
    # 4 server unavailable
    stop(); px("fault?m=POST%20/auth/refresh&kind=503"); n0=len(log()); start(); wait("id:session-pending",60); check("server 503 at the start: waiting, no login page",not login_page() and count("FAULT-503",n0)>0); time.sleep(22)
    x=wait("id:session-retry"); px("ok"); n1=len(log()); sh(f"input tap {(x['b'][0]+x['b'][2])//2} {(x['b'][1]+x['b'][3])//2}"); time.sleep(2); check("Try Again after the server is back: renewed at once",count(" 200 POST /auth/refresh",n1)==1); wait("id:tab-home",60); check("and signed in",True)
    sh("settings put system font_scale 1.3"); stop(); net(False); start(); wait("id:session-pending",60); time.sleep(1); shot("03-offline-start-large-text"); ok=scroll_to("id:logout",3) is not None; check("with large text both buttons can be reached",ok); sh("settings put system font_scale 1.0"); net(True); stop(); start(); wait("id:tab-home",60)
    finish("1-start-and-reconnect")
def b():
    # 5 renewal interrupted while the app is in use
    net(True); px("ok"); stop(); start(); wait("id:tab-home",60); time.sleep(3)
    for kind,label in (("drop","connection lost"),("503","server 503")):
        px("expire"); px("fault?m=POST%20/auth/refresh&kind="+kind); n0=len(log()); tap("id:tab-orders"); e=wait("t:Try Again",60); shot("04-renewal-"+kind); check(label+" during the renewal: the screen reports it, the customer stays signed in",not login_page() and find("id:tab-home") is not None and count("FAULT-"+kind,n0)>0,f"{count('FAULT-'+kind,n0)} refused renewals")
        px("ok"); n1=len(log()); tap("t:Try Again"); time.sleep(3); check(label+": Try Again works afterwards with one renewal",find("t:Try Again") is None and count(" 200 POST /auth/refresh",n1)==1 and count(" 200 GET /orders",n1)>=1 and not login_page())
        tap("id:tab-home"); stop(); start(); wait("id:tab-home",60); time.sleep(2)
    px("expire"); px("fault?m=POST%20/auth/refresh&kind=hang&n=1"); n0=len(log()); tap("id:tab-cart"); time.sleep(40); check("a renewal without an answer is given up after 30 s and the session survives",count("FAULT-hang",n0)==1 and count(" 200 POST /auth/refresh",n0)==1 and not login_page() and find("id:tab-home") is not None)
    px("ok"); tap("id:tab-home"); time.sleep(1); px("expire"); net(False); tap("id:tab-orders"); time.sleep(12); shot("05-in-use-offline"); check("flight mode while the access token expires: still signed in",not login_page() and find("id:tab-home") is not None); net(True); n0=len(log())
    if find("t:Try Again"): tap("t:Try Again")
    else: tap("id:tab-home"); tap("id:tab-cart")
    time.sleep(4); check("works again after the reconnect",not login_page() and count(" 200 POST /auth/refresh",n0)<=1 and count(" 200 GET",n0)>0)
    px("expire"); n0=len(log()); stop(); start(); wait("id:tab-home",60); sh("input keyevent 3"); time.sleep(3); px("expire"); time.sleep(5); start(); tap("id:tab-cart"); time.sleep(3); check("background, expired access token, back: renewed without a login",not login_page())
    sh("input keyevent 3"); time.sleep(2); sh("am kill "+PKG); time.sleep(1); dead=sh("pidof "+PKG).strip()==""; start(); check("a process that Android ended starts signed in",dead and wait("id:tab-home",60) is not None)
    finish("2-renewal-in-use")
def c():
    # 6 open order
    net(True); px("ok"); stop(); start(); wait("id:tab-home",60); o0=int(px("orders")); tap("id:tab-categories"); tap("id^:category-"); tap("id^:open-product-"); wait("id:add-to-cart"); time.sleep(1); tap("id:add-to-cart"); wait("id:add-success")
    for _ in range(4):
        if find("id:tab-cart"): break
        back()
    tap("id:tab-cart"); wait("id^:cart-item-"); tap("t:Proceed to Checkout"); wait("id:place-order"); time.sleep(1)
    posts=lambda n0:[l for l in log()[n0:] if " POST /orders" in l]
    px("lose?m=POST%20/orders"); n0=len(log()); scroll_to("id:place-order"); tap("id:place-order"); wait("id:pending-order-notice",60); check("answer of the order lost: one order on the server, outcome open in the app",int(px("orders"))==o0+1 and len(posts(n0))==1)
    stop(); net(False); start(); wait("id:session-pending",60); shot("06-offline-start-with-open-order"); check("offline restart with an open order: waiting page",not login_page()); net(True); wait("id:tab-home",90); wait("id:pending-order-notice",30); shot("07-open-order-after-reconnect"); check("after the reconnect the open order is still known, nothing was sent by itself",len(posts(n0))==1)
    tap("id:tab-cart"); tap("id:finish-order"); wait("id:place-order"); time.sleep(2); px("expire"); px("fault?m=POST%20/auth/refresh&kind=503"); scroll_to("id:place-order"); tap("id:place-order"); time.sleep(5); ok=find("id:pending-order-notice") is not None or (swipe(False),find("id:pending-order-notice"))[1] is not None; shot("08-repetition-without-renewal"); check("the renewal fails during the repetition: the order stays open, no login",ok and not login_page() and int(px("orders"))==o0+1)
    px("ok"); scroll_to("id:place-order"); tap("id:place-order"); wait("t:Order placed successfully",60); time.sleep(1); shot("09-order-confirmed"); l=posts(n0); keys={x.split("key=")[1].split()[0] for x in l if "key=" in x}; check("finished with the same key: one order",int(px("orders"))==o0+1 and len(keys)==1,f"{len(l)} requests, {len(keys)} key")
    finish("3-open-order")
def d():
    # 7 log out and revocation
    net(True); px("ok"); stop(); start(); wait("id:tab-home",60); tap("id:tab-profile"); wait("id:logout"); net(False); n0=len(log()); scroll_to("id:logout"); tap("id:logout"); tap("id:logout-confirm"); wait("id:phone-input",60); check("log out while offline: login page at once",count("/auth/logout",n0)==0); net(True); check("the server was not told, its session is still active (as before this fix)",px("me")=="200"); stop(); start(); wait("id:phone-input",60); time.sleep(5); check("after the reconnect and a restart: still logged out",login_page() and count("/auth/refresh",n0)==0)
    do_login(P1); n0=len(log()); tap("id:tab-profile"); wait("id:logout"); scroll_to("id:logout"); tap("id:logout"); tap("id:logout-confirm"); wait("id:phone-input",60); time.sleep(1); check("log out online: the session is closed on the server",count(" 204 POST /auth/logout",n0)==1 and px("me")=="401")
    time.sleep(31); do_login(P1); stop(); net(False); start(); wait("id:session-pending",60); tap("id:logout"); wait("id:logout-confirm"); shot("10-logout-while-waiting"); tap("id:logout-confirm"); wait("id:phone-input",60); check("log out on the waiting page: login page",True); net(True); stop(); start(); wait("id:phone-input",60); check("and it stays logged out",True)
    time.sleep(31); do_login(P1); stop(); net(False); start(); wait("id:session-pending",60); r=px("revoke"); check("revoked on the server while the app is offline: still waiting",r=="204" and find("id:session-pending") is not None); net(True); wait("id:phone-input",90); check("after the reconnect the server refuses the session and the login opens",count("401 POST /auth/refresh")>0); shot("11-revoked-after-reconnect")
    c=sh("logcat -d -b crash"); check("no crash of the app",PKG not in c); lg=sh("logcat -d"); check("no token in the device log","refreshToken" not in lg and not re.search(r"eyJ[A-Za-z0-9_-]{20,}",lg))
    finish("4-logout-and-revocation")
globals()[sys.argv[1]]()
