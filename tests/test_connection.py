import base64,hmac,os,socket,struct,subprocess,time,tempfile,pathlib,sys
from cryptography.hazmat.primitives.ciphers import Cipher,algorithms,modes
from cryptography.hazmat.primitives.padding import PKCS7
dest=('127.0.0.1',43789)
root=pathlib.Path(__file__).resolve().parents[1]
work=root/'build'/'connection-tests';work.mkdir(parents=True,exist_ok=True)
harness=work/'Harness.exe'
source=(root/'windows'/'SecureReceiver.cs').read_text(encoding='utf-8')
# The harness uses its own port and should never accept LAN clients.
assert 'IPAddress.Any,port' in source
(work/'SecureReceiver.cs').write_text(source.replace('IPAddress.Any,port','IPAddress.Loopback,port'),encoding='utf-8')
compiler=[str(pathlib.Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
          '/nologo','/codepage:65001','/r:System.Security.dll']
sources=[str(root/'tests'/'ReceiverHarness.cs'),
          str(work/'SecureReceiver.cs')]+[str(root/'windows'/f) for f in
          ('DeviceNames.cs','AudioSession.cs','MediaChannel.cs','Receiver.cs','PcLink.cs','OutputGain.cs','Bonjour.cs')]
subprocess.run(compiler+['/out:'+str(harness)]+sources,check=True)
names=work/'DeviceNamesTest.exe'
subprocess.run(compiler+['/out:'+str(names),'/main:DeviceNamesTest']+sources+[str(root/'tests'/'DeviceNamesTest.cs'),
                         str(root/'windows'/'PcPlayer.cs'),str(root/'windows'/'MediaPlayerBridge.cs'),
                         str(root/'tests'/'MediaPlayerBridgeTest.cs')],check=True)
with tempfile.TemporaryDirectory() as test_folder:
 subprocess.run([str(names),test_folder],check=True)
temporary=tempfile.TemporaryDirectory();store=pathlib.Path(temporary.name)/'devices.dat'
def start():
 global p
 p=subprocess.Popen([str(harness),str(store)],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
 assert p.stdout.readline().strip()=='ready'
 # The harness starts the receiver on a worker. Wait for its UDP bind, including
 # after a restart, before sending a single-use pairing request.
 with socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as probe:
  probe.settimeout(.15)
  nonce=b(os.urandom(16))
  until=time.monotonic()+4
  while time.monotonic()<until:
   try:
    probe.sendto(('NEAR|'+nonce).encode(),dest)
    if probe.recv(1024).startswith(('PC|'+nonce+'|').encode()):return
   except (ConnectionResetError,TimeoutError):
    time.sleep(.05)
  end()
  raise TimeoutError('receiver did not open its UDP port')
def cmd(t):
 p.stdin.write(t+'\n');p.stdin.flush();return p.stdout.readline().strip()
def end(): p.stdin.write('exit\n');p.stdin.flush();assert p.wait(timeout=5)==0
s=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);s.settimeout(.3)
def b(x):return base64.b64encode(x).decode()
def mac(k,m):return hmac.digest(k,m.encode() if isinstance(m,str) else m,'sha256')
def signed(text):return (text+'|'+b(mac(key,text))).encode()
def connect(mode,names=False):
 pre='|'.join([link,b(os.urandom(16)),mode,('N1:' if names else '')+b(b'Phone')]);s.sendto(signed('H|'+pre),dest)
 reply=s.recv(512).decode();body,tag=reply.rsplit('|',1);assert b(mac(key,body))==tag and body.startswith('C|'+pre+'|')
 proof=body[2:];fields=proof.split('|');s.sendto(signed('|'.join(['F',link,fields[1],fields[4],mode])),dest)
 reply=s.recv(512).decode()
 if names:
  head,name,tag=reply.split('|')
  assert head=='OKN' and tag==b(mac(key,'OKN|'+proof+'|'+name))
 else:assert reply=='OK|'+b(mac(key,'OK|'+proof))
 return proof
def silent():
 try:s.recv(512)
 except TimeoutError:return
 raise AssertionError('unexpected acceptance')

def check_names():
 global key,link
 public=b('Мой ПК 🎧'.encode());private=b('Друг'.encode())
 assert cmd('own '+public)=='saved'
 pair('Original')
 assert cmd('alias '+link+' '+private)=='saved'
 assert cmd('level '+link+' 57')=='57'
 previous=b(b'Original')
 def announce(mode,name):
  pre='|'.join([link,b(os.urandom(16)),mode,'N1:'+name])
  s.sendto(signed('H|'+pre),dest)
  challenge=s.recv(512).decode();body,tag=challenge.rsplit('|',1)
  assert body.startswith('C|'+pre+'|') and tag==b(mac(key,body))
  proof=body[2:];f=proof.split('|')
  return proof,signed('|'.join(['F',link,f[1],f[4],mode]))
 original=link
 for mode,value in [('pair','Изменённое | имя'),('play','x'*39)]:
  name=b(value.encode())
  proof,finish=announce(mode,name)
  assert cmd('names '+link)==previous+' '+private
  for _ in range(2):
   s.sendto(finish,dest)
   assert s.recv(512).decode()=='OKN|'+public+'|'+b(mac(key,'OKN|'+proof+'|'+public))
  assert cmd('names '+link)==name+' '+private
  assert cmd('level '+link)=='57' and cmd('order')==original
  previous=name
 end();start()
 assert cmd('names '+link)==previous+' '+private
 nonce=b(os.urandom(16));s.sendto(('NEAR|'+nonce).encode(),dest)
 assert s.recv(512).decode().split('|')[-1]==public
 # Only the peer's authenticated name can suggest replacing a pairing.
 pair('x'*39,False)
 assert cmd('choices')=='1' and cmd('replace '+original)=='True'
 connect('pair')
 assert cmd('names '+link)==previous+' '+private
 assert cmd('alias '+link+' -')=='saved'
 assert cmd('names '+link)==previous+' '+previous
 assert cmd('own -')=='saved'
 print('PASS: authenticated names, signed reply, alias persistence, reset, replacement and levels')

def control_packet(magic,cipher_key,tag_key,serial,plain):
 iv=os.urandom(16)
 cipher=Cipher(algorithms.AES(cipher_key),modes.CBC(iv)).encryptor()
 pad=PKCS7(128).padder()
 data=magic+struct.pack('>I',serial)+iv+cipher.update(pad.update(plain)+pad.finalize())+cipher.finalize()
 return data+mac(tag_key,data)[:16]

def check_live_names():
 global key,link
 first=pair('First');second=pair('Second')
 private=b('Друг'.encode());public=b('Мой ПК | 🎧'.encode())
 assert cmd('alias '+first[1]+' '+private)=='saved'
 with socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as a,socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as c:
  channels=[]
  for (key,link),audio in ((first,a),(second,c)):
   proof=connect('play',names=True)
   audio.settimeout(2)
   auth=mac(key,'mac|'+proof)
   enc=mac(key,'media-enc|names-v1|'+proof)
   tag=mac(key,'media-mac|names-v1|'+proof)
   channels.append((audio,auth,enc,tag))
  assert cmd('own '+public)=='saved'
  # A signed heartbeat identifies the stream endpoint even with music sharing off.
  for audio,auth,enc,tag in channels:
   ping=b'P'+struct.pack('>I',1)
   audio.sendto(ping+mac(auth,ping)[:16],dest)
   assert audio.recv(512)[:5]==b'Q'+ping[1:]
   packet=audio.recv(512)
   assert packet[:4]==b'ADN2' and packet[-16:]==mac(tag,packet[:-16])[:16]
   dec=Cipher(algorithms.AES(enc),modes.CBC(packet[8:24])).decryptor()
   unpad=PKCS7(128).unpadder()
   assert unpad.update(dec.update(packet[24:-16])+dec.finalize())+unpad.finalize()==public.encode()
  audio,auth,enc,tag=channels[0]
  latest=b('Новый телефон 🎶'.encode())
  change=control_packet(b'ADN1',enc,tag,2,latest.encode())
  for data in [change,change,control_packet(b'ADN1',enc,tag,1,b'T2xk')]:audio.sendto(data,dest)
  ping=b'P'+struct.pack('>I',2)
  audio.sendto(ping+mac(auth,ping)[:16],dest)
  assert audio.recv(512)[:5]==b'Q'+ping[1:]
  assert cmd('names '+first[1])==latest+' '+private
  assert cmd('names '+second[1])=='UGhvbmU= UGhvbmU='
 end();start()
 assert cmd('alias '+first[1]+' -')=='saved' and cmd('names '+first[1])==latest+' '+latest
 assert cmd('own -')=='saved'
 print('PASS: live PC receiver, two senders, independent sockets, alias and latest name persisted')

def check_player(proof,other_id):
 # The receiver replies to the active media socket, which differs from the pairing socket.
 cipher_key=mac(key,'media-enc|'+proof)
 tag_key=mac(key,'media-mac|'+proof)
 def send_info(serial,plain):
  audio.sendto(control_packet(b'ADM5',cipher_key,tag_key,serial,plain),dest)
 def expect(text):
  until=time.monotonic()+2
  while cmd('player '+link)!=text:
   assert time.monotonic()<until,'No matching player state'
   time.sleep(.025)
 with socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as audio:
  audio.settimeout(2)
  send_info(1,b'7|1|12000|180000|UmVhZA==||')
  expect('Read')
  assert cmd('seek '+link)=='False'
  send_info(2,b'7|61|12000|180000|VHJhY2s=||')
  expect('Track')
  assert cmd('player '+other_id)=='-' and cmd('seek '+other_id)=='False'
  assert cmd('seek '+link)=='True'
  data,addr=audio.recvfrom(1024)
  assert addr==dest and data[:4]==b'ADC5' and data[-16:]==mac(tag_key,data[:-16])[:16]
  dec=Cipher(algorithms.AES(cipher_key),modes.CBC(data[8:24])).decryptor()
  unpad=PKCS7(128).unpadder()
  assert unpad.update(dec.update(data[24:-16])+dec.finalize())+unpad.finalize()==b'7|S|34000'
  send_info(3,b'0|0|0|0|||')
  expect('-')
  assert cmd('seek '+link)=='False'
 print('PASS: player update, permission, per-source routing, seek reply and clearing over UDP')

from cryptography.hazmat.primitives.asymmetric import rsa,padding
from cryptography.hazmat.primitives import hashes
import hashlib
def pair(name,approve=True):
 global key,link
 s.settimeout(3)
 nonce=b(os.urandom(16));s.sendto(('NEAR|'+nonce).encode(),dest)
 typ,n,pc,_=s.recv(1024).decode().split('|')
 key=os.urandom(32);commit=b(hashlib.sha256(key).digest())
 s.sendto(('|'.join(['JOIN',pc,commit,b(name.encode())])).encode(),dest)
 offer=s.recv(1024).decode();_,_,_,link,c,_,_,m,e=offer.split('|')
 assert c==commit
 pub=rsa.RSAPublicNumbers(int.from_bytes(base64.b64decode(e),'big'),int.from_bytes(base64.b64decode(m),'big')).public_key()
 encrypted=pub.encrypt(key,padding.OAEP(padding.MGF1(hashes.SHA1()),hashes.SHA1(),None))
 s.sendto(('OPEN|'+link+'|'+b(encrypted)).encode(),dest)
 assert s.recv(512).decode()=='WAIT|'+b(mac(key,'wait|'+offer))
 digits='%06d'%(int.from_bytes(mac(key,'compare|'+offer)[:4],'big')%1000000)
 assert cmd('digits')==digits
 if approve:
  cmd('allow '+digits);connect('pair')
 return key,link
def packet(i,enc,auth):
 seq=struct.pack('>I',i);h=b'AD2P'+bytes(8)+seq
 payload=Cipher(algorithms.AES(enc),modes.CTR(seq+bytes(12))).encryptor().update(bytes(960))
 return h+payload+mac(auth,h+payload)[:16]

def check_replacement():
 global key,link
 first=pair('Same');second=pair('Same')
 assert cmd('count')=='2'
 assert cmd('order')==second[1]+' '+first[1]
 assert cmd('reverse')=='True' and cmd('order')==first[1]+' '+second[1]
 assert cmd('duplicate')=='False'
 # Approval without a completed handshake must not change the stored keys.
 pending=pair('Same',False);assert cmd('choices')=='2'
 assert cmd('replace '+first[1])=='True' and cmd('has '+pending[1])=='False'
 end();start()
 assert cmd('count')=='2' and cmd('has '+first[1])=='True'
 assert cmd('order')==first[1]+' '+second[1]
 assert cmd('reverse')=='True'
 assert cmd('level '+first[1]+' 42')=='42'
 third=pair('Same',False)
 assert cmd('replace '+first[1])=='True'
 s.settimeout(.18)
 s.sendto(signed('|'.join(['H',link,b(os.urandom(16)),'play',b(b'Phone')])),dest);silent()
 s.sendto(signed('|'.join(['F',link,b(os.urandom(16)),b(os.urandom(16)),'pair'])),dest);silent()
 assert cmd('has '+first[1])=='True'
 s.settimeout(3)
 proof=connect('pair')
 assert cmd('has '+first[1])=='False' and cmd('has '+second[1])=='True' and cmd('has '+link)=='True'
 assert cmd('count')=='2' and cmd('level '+link)=='42'
 assert cmd('order')==second[1]+' '+third[1]
 print('PASS: new sources first, persisted reorder, invalid reorder rejected, replacement retained slot')
 f=proof.split('|');finish=signed('|'.join(['F',link,f[1],f[4],'pair']))
 s.sendto(finish,dest);assert s.recv(512)==('OK|'+b(mac(key,'OK|'+proof))).encode()
 assert cmd('count')=='2' and cmd('level '+link)=='42'
 print('PASS: selected replacement, interruption, volume transfer and repeated finish')
 # A session starting after confirmation must protect the existing key too.
 fourth=pair('Same',False)
 assert cmd('replace '+third[1])=='True'
 key,link=third;connect('play')
 key,link=fourth;s.settimeout(.3)
 try:connect('pair')
 except TimeoutError:pass
 else:raise AssertionError('replaced an active session')
 assert cmd('has '+third[1])=='True' and cmd('has '+fourth[1])=='False'
 pair('Same',False);assert cmd('choices')=='1'
 assert cmd('replace '+third[1])=='False'
 assert cmd('count')=='2'
 print('PASS: active keys protected before and after confirmation')

start()
try:
 check_replacement()
 end();store=pathlib.Path(temporary.name)/'names.dat';start();check_names()
 if '--pairing-only' in sys.argv:sys.exit(0)
 end();store=pathlib.Path(temporary.name)/'live-names.dat';start();check_live_names()
 end();store=pathlib.Path(temporary.name)/'streaming.dat';start()
 first=pair('Test A');second=pair('Test B')
 assert cmd('reverse')=='True'
 end();start();assert cmd('count')=='2'
 sessions=[]
 for key,link in (first,second):
  proof=connect('play');sessions.append((mac(key,'enc|'+proof),mac(key,'mac|'+proof)))
  f=proof.split('|');finish=signed('|'.join(['F',link,f[1],f[4],'play']))
  s.sendto(finish,dest);assert s.recv(512)==('OK|'+b(mac(key,'OK|'+proof))).encode()
 check_player(proof,first[1])
 assert cmd('order')==first[1]+' '+second[1]
 if '--player-only' in sys.argv:sys.exit(0)
 cmd('volume 0 30');cmd('volume 1 80')
 for i in range(80):
  for enc,auth in sessions:
   s.sendto(packet(i,enc,auth),dest)
   if i%40==0:
    ack=s.recv(32);assert ack[5:]==mac(auth,ack[:5])[:16]
  time.sleep(.005)
 assert cmd('active 0')=='True' and cmd('active 1')=='True'
 print('PASS: two sources, persistence, repeated handshake finish')
 # A brief complete network outage must preserve counters and session keys.
 time.sleep(3)
 s.sendto(packet(80,*sessions[0]),dest);assert s.recv(32)[0]==75
 print('PASS: same session after three-second outage')
 auth=sessions[0][1]
 # Keep the connection alive without audio. Pongs authenticate a separate counter.
 for i in range(12):
  head=b'P'+struct.pack('>I',i);ping=head+mac(auth,head)[:16]
  s.sendto(ping,dest);pong=s.recv(32)
  assert pong[:5]==b'Q'+struct.pack('>I',i) and pong[5:]==mac(auth,pong[:5])[:16]
  time.sleep(1)
 s.sendto(ping,dest);s.settimeout(.2);silent()
 forged=bytearray(ping);forged[4]+=1;s.sendto(forged,dest);silent()
 s.settimeout(3);s.sendto(packet(120,*sessions[0]),dest);assert s.recv(32)[0]==75
 print('PASS: independent heartbeat, replay and tamper rejection, audio resumes')
 cmd('forget');s.settimeout(.2);s.sendto(packet(160,*sessions[0]),dest);silent()
 print('PASS: revocation invalidates audio and heartbeat')
 key,link=second;proof=connect('play');enc,auth=mac(key,'enc|'+proof),mac(key,'mac|'+proof)
 cmd('resume');time.sleep(1)
 s.settimeout(3);proof=connect('play');enc,auth=mac(key,'enc|'+proof),mac(key,'mac|'+proof)
 s.sendto(packet(0,enc,auth),dest);assert s.recv(32)[0]==75
 print('PASS: receiver socket rebuilt after resume')
 time.sleep(11);s.settimeout(.2);s.sendto(packet(40,enc,auth),dest);silent()
 s.settimeout(3);proof=connect('play');s.sendto(packet(0,mac(key,'enc|'+proof),mac(key,'mac|'+proof)),dest);assert s.recv(32)[0]==75
 print('PASS: expired session reconnects with fresh keys')
finally:
 if p.poll() is None:end()
 s.close();temporary.cleanup()
