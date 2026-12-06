# নেট কল: নিজের TURN সার্ভার (coturn) সেটআপ

নেট কলে অফিসের ব্রাউজার আর অভিভাবকের অ্যাপ সরাসরি (peer to peer) কথা বলে। মোবাইল ডাটা বা কড়া রাউটারের পেছনে
সরাসরি পথ প্রায়ই বন্ধ থাকে। তখন অডিও আপনার নিজের **TURN সার্ভার** (coturn) হয়ে যায়। কোনো Agora/Twilio নেই, মিনিটের খরচ নেই,
শুধু সার্ভার আর ব্যান্ডউইথ আপনার।

TURN না থাকলেও কল চলবে শুধু STUN দিয়ে (একই Wi-Fi বা সাধারণ রাউটারে), কিন্তু মোবাইল ডাটায় অনেক কল লাগবে না।
পেজে তখন হলুদ সতর্কবার্তা দেখাবে: «TURN সার্ভার সেট নেই…»।

---

## ১. কোন সার্ভারে বসাবেন

- **একটা ছোট Linux VPS** (Ubuntu 22.04 বা 24.04)। coturn মূলত Linux-এর জন্য। Windows IIS সার্ভারে না বসানোই ভালো।
- 1 vCPU, 1 GB RAM যথেষ্ট। একটা relay কলে আনুমানিক ৫০–১০০ kbps প্রতি দিকে লাগে (Opus অডিও)।
  ১০০টা একসাথে relay কল ≈ ১০–২০ Mbps।
- সার্ভারের **public IP** থাকতে হবে। বাংলাদেশের কাছের লোকেশন (সিঙ্গাপুর / মুম্বাই) নিলে দেরি (latency) কম হবে।
- একটা সাব-ডোমেইন ঠিক করুন, যেমন `turn.sikkhaloy.com`, আর DNS-এ এর **A record** VPS-এর public IP-তে দিন।

## ২. coturn ইনস্টল

```bash
sudo apt update
sudo apt install -y coturn
# সার্ভিস চালু করার অনুমতি
sudo sed -i 's/^#\?TURNSERVER_ENABLED=.*/TURNSERVER_ENABLED=1/' /etc/default/coturn
```

## ৩. গোপন key (static-auth-secret) বানান

```bash
openssl rand -hex 32
```

এই লম্বা লেখাটাই আপনার `TurnSecret`। এটা শুধু দুই জায়গায় থাকবে: coturn-এর কনফিগ আর SyncApi-এর
`appsettings.Secrets.json`। কোথাও কমিট করবেন না, চ্যাটে পাঠাবেন না।

## ৪. `/etc/turnserver.conf`

পুরোনো ফাইলের ব্যাকআপ রেখে এটা লিখুন (`<...>` গুলো বদলান):

```ini
# ---- পোর্ট ----
listening-port=3478
tls-listening-port=5349
# relay (অডিও) পোর্ট রেঞ্জ: firewall-এও এই রেঞ্জ খুলতে হবে
min-port=49160
max-port=49200

# VPS-এ public IP সরাসরি থাকলে শুধু external-ip=<PUBLIC_IP>
# cloud-এ private IP + NAT থাকলে: external-ip=<PUBLIC_IP>/<PRIVATE_IP>
external-ip=<PUBLIC_IP>

# ---- লগইন: SyncApi সময়-সীমিত username/password বানায় (TURN REST API) ----
use-auth-secret
static-auth-secret=<TurnSecret>
realm=turn.sikkhaloy.com

# ---- TLS (ঐচ্ছিক কিন্তু ভালো: কিছু অফিস নেটওয়ার্ক শুধু 443/5349 TLS ছাড়ে) ----
cert=/etc/letsencrypt/live/turn.sikkhaloy.com/fullchain.pem
pkey=/etc/letsencrypt/live/turn.sikkhaloy.com/privkey.pem

# ---- নিরাপত্তা ----
fingerprint
no-cli
no-multicast-peers
no-tlsv1
no-tlsv1_1
stale-nonce=600
# ভিতরের/প্রাইভেট নেটওয়ার্কে relay বন্ধ (কেউ যেন আপনার সার্ভার দিয়ে ভিতরের মেশিনে ঢুকতে না পারে)
denied-peer-ip=0.0.0.0-0.255.255.255
denied-peer-ip=10.0.0.0-10.255.255.255
denied-peer-ip=100.64.0.0-100.127.255.255
denied-peer-ip=127.0.0.0-127.255.255.255
denied-peer-ip=169.254.0.0-169.254.255.255
denied-peer-ip=172.16.0.0-172.31.255.255
denied-peer-ip=192.168.0.0-192.168.255.255
# একজন ব্যবহারকারী/মোট কত allocation
user-quota=12
total-quota=1200

log-file=/var/log/turnserver.log
simple-log
```

TLS এখনই না চাইলে `tls-listening-port`, `cert`, `pkey` লাইন তিনটা `#` দিয়ে বন্ধ রাখুন।

### TLS সার্টিফিকেট (ঐচ্ছিক)

```bash
sudo apt install -y certbot
sudo certbot certonly --standalone -d turn.sikkhaloy.com     # এ সময় পোর্ট 80 খোলা থাকতে হবে
sudo chmod 755 /etc/letsencrypt/live /etc/letsencrypt/archive
sudo chgrp -R turnserver /etc/letsencrypt/archive/turn.sikkhaloy.com && sudo chmod -R g+r /etc/letsencrypt/archive/turn.sikkhaloy.com
```

## ৫. Firewall

VPS-এর ভিতরে (ufw) **এবং** cloud প্যানেলের firewall/security group দুই জায়গাতেই খুলুন:

```bash
sudo ufw allow 3478/udp
sudo ufw allow 3478/tcp
sudo ufw allow 5349/tcp          # TLS নিলে
sudo ufw allow 49160:49200/udp   # relay অডিও
sudo ufw allow 22/tcp            # SSH বন্ধ করবেন না
sudo ufw enable
```

## ৬. চালু ও পরীক্ষা

```bash
sudo systemctl enable coturn
sudo systemctl restart coturn
sudo systemctl status coturn --no-pager
sudo tail -n 50 /var/log/turnserver.log
```

একটা পরীক্ষার username/password বানান (VPS-এ):

```bash
SECRET='<TurnSecret>'
U="$(( $(date +%s) + 3600 )):test"
P=$(echo -n "$U" | openssl dgst -binary -sha1 -hmac "$SECRET" | base64)
echo "username: $U"; echo "password: $P"
```

তারপর কম্পিউটারের Chrome-এ খুলুন: `https://webrtc.github.io/samples/src/content/peerconnection/trickle-ice/`
- STUN or TURN URI: `turn:turn.sikkhaloy.com:3478?transport=udp`, username/password উপরেরটা দিয়ে **Add Server**।
- **Gather candidates** চাপুন। তালিকায় `relay` টাইপের candidate এলে TURN ঠিক আছে।

## ৭. SyncApi-তে বসানো

লাইভ সার্ভারে `C:\inetpub\HybridApi\appsettings.Secrets.json` খুলে (না থাকলে বানিয়ে) একটা `NetCall` সেকশন যোগ করুন।
পুরোনো সেকশনগুলো (ShurjoPay, FaceVoice ইত্যাদি) যেমন আছে তেমন রাখবেন, শুধু কমা দিয়ে এটা যোগ করবেন:

```json
{
  "NetCall": {
    "TurnUrls": [
      "turn:turn.sikkhaloy.com:3478?transport=udp",
      "turn:turn.sikkhaloy.com:3478?transport=tcp",
      "turns:turn.sikkhaloy.com:5349?transport=tcp"
    ],
    "TurnSecret": "<TurnSecret>",
    "CredentialTtlMinutes": 180,
    "RingSeconds": 45
  }
}
```

- TLS না নিলে `turns:` লাইনটা বাদ দিন।
- STUN নিজে থেকে বসে: `stun:turn.sikkhaloy.com:3478` আর `stun:stun.l.google.com:19302`।
  আলাদা চাইলে `"StunUrls": ["stun:..."]` দিন।
- `appsettings.Secrets.json` reloadOnChange, তবু বদলের পর HybridApi app pool একবার Recycle করুন।
- নেট কল পুরো বন্ধ রাখতে চাইলে: `"Enabled": false`।
- Publish করার সময় `appsettings.Secrets.json` আর `App_Data\firebase-adminsdk.json` মুছে যাচ্ছে না, খেয়াল রাখুন।

username হয় `মেয়াদ-শেষের-সময়:s<SchoolID>`, password হয় `base64(HMAC-SHA1(TurnSecret, username))`।
coturn একই secret দিয়ে মিলিয়ে নেয়, তাই coturn-এ আলাদা ইউজার বানাতে হয় না। মেয়াদ (ডিফল্ট ১৮০ মিনিট) শেষ হলে
পুরোনো username আর কাজ করে না।

## ৮. সমস্যা হলে

| লক্ষণ | কী দেখবেন |
| --- | --- |
| Wi-Fi-তে কল লাগে, মোবাইল ডাটায় লাগে না | TURN কাজ করছে না: firewall-এ 3478 UDP/TCP আর 49160–49200 UDP, `external-ip`, Secrets-এর `TurnUrls`/`TurnSecret` |
| trickle-ice পেজে `relay` আসে না, লগে `401` | secret দুই জায়গায় এক নয়, বা VPS-এর ঘড়ি ভুল (`timedatectl` দিয়ে NTP চালু করুন) |
| কল কিছুক্ষণ পরে কেটে যায় | `CredentialTtlMinutes` কম, বা ফোনে অ্যাপ ব্যাকগ্রাউন্ডে গেলে (এখনকার সংস্করণে কল স্ক্রিন খোলা রাখতে হয়) |
| অফিস অফিসের নেটওয়ার্ক শুধু 443 ছাড়ে | TLS চালু করে `turns:` দিন; চাইলে coturn-কে আলাদা IP-তে `tls-listening-port=443` দিন |
