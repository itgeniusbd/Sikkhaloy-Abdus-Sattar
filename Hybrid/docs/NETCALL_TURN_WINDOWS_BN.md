# নেট কল: উইন্ডোজ সার্ভারে TURN (eturnal) বসানোর গাইড

এই গাইড উইন্ডোজ VM (LOOPS-IT-VM-1)-এর জন্য। লিনাক্স VPS হলে পুরোনো গাইড `NETCALL_COTURN_SETUP_BN.md` দেখুন।

**eturnal কেন:** coturn উইন্ডোজে ঠিকমতো চলে না। eturnal-এর অফিসিয়াল উইন্ডোজ ইনস্টলার আছে, এটা উইন্ডোজ সার্ভিস হিসেবে চলে। আমাদের SyncApi যে পাসওয়ার্ড পদ্ধতি ব্যবহার করে (TURN REST API: username = `মেয়াদ-শেষের-সময়:লেবেল`, password = `Base64(HMAC-SHA1(secret, username))`), eturnal ঠিক সেটাই মানে। তাই কোড বদলাতে হবে না।

> কখনো আসল secret এই ফাইলে, git-এ, স্ক্রিনশটে বা চ্যাটে দেবেন না। নিচে যেখানে `<...>` আছে, সেখানে নিজের মান বসাবেন।

---

## ধাপ ১: DNS

আপনার DNS প্যানেলে একটা A রেকর্ড:

| Type | Name | Value |
|---|---|---|
| A | `turn` | VM-এর পাবলিক IP (যেটায় `hybrid.sikkhaloy.com` আছে) |

TURN `hybrid.sikkhaloy.com`-এর IIS সাইটের ভিতরে বসে না। এটা আলাদা পোর্টে (3478) চলে, তাই আলাদা নাম `turn.sikkhaloy.com`। Cloudflare ব্যবহার করলে এই রেকর্ডের Proxy **বন্ধ** (DNS only, ধূসর মেঘ) রাখবেন, নইলে UDP যাবে না।

পরীক্ষা (যেকোনো পিসির PowerShell):

```powershell
Resolve-DnsName turn.sikkhaloy.com
```

---

## ধাপ ২: পাবলিক IP আর NAT দেখা

VM-এ PowerShell (Administrator) খুলে:

```powershell
(Invoke-RestMethod https://api.ipify.org)          # বাইরে থেকে দেখা পাবলিক IP
Get-NetIPAddress -AddressFamily IPv4 | Select IPAddress, InterfaceAlias
```

- পাবলিক IP-টা যদি লিস্টে থাকে: VM সরাসরি পাবলিক IP-তে আছে। সবচেয়ে সহজ।
- লিস্টে শুধু `10.x`, `172.16–31.x` বা `192.168.x` থাকলে: VM NAT-এর পিছনে। তখন InterCloud প্যানেলে ওই পাবলিক IP থেকে VM-এ পোর্ট ফরওয়ার্ড (ধাপ ৫) লাগবে, আর নিচের config-এ `relay_ipv4_addr`-এ **পাবলিক IP**-ই বসবে।

দুইটা IP-ই লিখে রাখুন, পরে লাগবে।

---

## ধাপ ৩: eturnal ইনস্টল

1. VM-এ ব্রাউজারে যান: https://eturnal.net/download/windows/
2. সবচেয়ে নতুন `eturnal-<version>-x64.exe` নামান (এখন 1.12.3)।
3. Administrator হিসেবে চালিয়ে Next দিয়ে শেষ করুন। দরকারি Visual C++ রানটাইম ইনস্টলার নিজেই বসায়।

ইনস্টলার যা করে:
- ফাইল বসায় `C:\Program Files\eturnal`-এ
- config: `C:\Program Files\eturnal\etc\eturnal.yml`
- লগ: `C:\Program Files\eturnal\log\eturnal.log`
- eturnal-কে উইন্ডোজ সার্ভিস হিসেবে রেজিস্টার করে, Startup type **Automatic (Delayed Start)** দিয়ে চালু করে দেয়। এটা বদলাবেন না, নইলে রিবুটের সময় নেটওয়ার্ক আসার আগে চালু হয়ে ব্যর্থ হতে পারে।

সার্ভিস আছে কিনা দেখুন:

```powershell
Get-Service *eturnal*
```

---

## ধাপ ৪: secret বানানো আর `eturnal.yml` ঠিক করা

### ৪.১ secret বানান (PowerShell)

```powershell
$b = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
($b | ForEach-Object { $_.ToString('x2') }) -join ''
```

৬৪ অক্ষরের একটা লেখা আসবে। এটাই secret। নিরাপদ জায়গায় (পাসওয়ার্ড ম্যানেজার) রাখুন। একই secret পরে `appsettings.Secrets.json`-এও বসবে।

### ৪.২ config বদলান

`C:\Program Files\eturnal\etc\eturnal.yml` Notepad (Run as administrator) দিয়ে খুলুন। **পুরো ফাইল মুছবেন না।** ইনস্টলার এতে কিছু পাথ বসিয়েছে। শুধু `eturnal:`-এর ভিতরের এই লাইনগুলো ঠিক করুন বা যোগ করুন:

```yaml
eturnal:

  ## শেয়ার করা secret (ধাপ ৪.১-এর লেখা):
  secret: "<এখানে-৬৪-অক্ষরের-secret>"

  listen:
    -
      ip: "0.0.0.0"
      port: 3478
      transport: udp
    -
      ip: "0.0.0.0"
      port: 3478
      transport: tcp

  ## VM-এর পাবলিক IPv4 (ধাপ ২-এর api.ipify.org-এর মান), NAT থাকলেও পাবলিকটাই:
  relay_ipv4_addr: "<পাবলিক-IP>"
  relay_ipv6_addr: none

  ## অডিও রিলের UDP পোর্ট (ফায়ারওয়ালে এই রেঞ্জই খুলবেন):
  relay_min_port: 49160
  relay_max_port: 49200

  realm: "turn.sikkhaloy.com"

  blacklist_peers:
    - recommended

  strict_expiry: false

  log_level: info
  log_rotate_size: 10485760
  log_rotate_count: 10
```

সাবধানতা:
- YAML-এ স্পেস গুনে লিখতে হয়, Tab নয়। `eturnal:`-এর নিচের সব লাইন ২ স্পেস ভিতরে।
- সব key ছোট হাতের অক্ষরে (`secret`, `listen`...)। বড় হাতের দিলে সার্ভিস চালু হবে না।
- যে লাইন একবারই থাকার কথা (যেমন `listen`, `relay_min_port`), সেটা দুইবার রাখবেন না। পুরোনোটা মুছে বা `#` দিয়ে বন্ধ করে নতুনটা দিন।
- 49160–49200 মানে ৪১টা পোর্ট, একসাথে মোটামুটি ১০–১৫টা কল। বেশি লাগলে দুই জায়গাতেই (config আর ফায়ারওয়াল) রেঞ্জ বাড়াবেন, যেমন 49160–49400।
- `realm` শুধু একটা নাম, পাসওয়ার্ডে প্রভাব নেই।

### ৪.৩ (ঐচ্ছিক) TLS 5349

খুব কড়া নেটওয়ার্কে (কিছু অফিস Wi-Fi) শুধু 443/TLS খোলা থাকে। সেজন্য পরে চাইলে `transport: tls` আর `port: 5349` দিয়ে আরেকটা listen যোগ করা যায়, সাথে `tls_crt_file` আর `tls_key_file`-এ `turn.sikkhaloy.com`-এর PEM সার্টিফিকেট। IIS-এর সার্টিফিকেট PFX ফরম্যাটে থাকে, PEM-এ রূপান্তর লাগবে। প্রথমবার এটা বাদ দিন, শুধু 3478 দিয়ে চালু করুন।

---

## ধাপ ৫: ফায়ারওয়াল

### ৫.১ উইন্ডোজ ফায়ারওয়াল (VM-এ PowerShell, Administrator)

```powershell
New-NetFirewallRule -DisplayName "eturnal TURN 3478 UDP" -Direction Inbound -Protocol UDP -LocalPort 3478 -Action Allow
New-NetFirewallRule -DisplayName "eturnal TURN 3478 TCP" -Direction Inbound -Protocol TCP -LocalPort 3478 -Action Allow
New-NetFirewallRule -DisplayName "eturnal relay 49160-49200 UDP" -Direction Inbound -Protocol UDP -LocalPort 49160-49200 -Action Allow
# শুধু TLS চালু করলে:
# New-NetFirewallRule -DisplayName "eturnal TURN 5349 TCP" -Direction Inbound -Protocol TCP -LocalPort 5349 -Action Allow
```

### ৫.২ InterCloud প্যানেল / নেটওয়ার্ক ফায়ারওয়াল

উইন্ডোজ ফায়ারওয়াল ছাড়াও InterCloud-এর প্যানেলে (Security Group / Firewall / Port Forwarding যে নামে থাকে) একই পোর্ট খুলতে হবে:

- UDP 3478
- TCP 3478
- UDP 49160–49200
- (TLS হলে) TCP 5349

VM NAT-এর পিছনে থাকলে (ধাপ ২) এই পোর্টগুলো পাবলিক IP থেকে VM-এর প্রাইভেট IP-তে **একই পোর্ট নম্বরে** ফরওয়ার্ড করতে হবে। প্যানেলে না পেলে InterCloud সাপোর্টকে এই লিস্টটা পাঠিয়ে খুলে দিতে বলুন।

---

## ধাপ ৬: সার্ভিস রিস্টার্ট আর লগ দেখা

```powershell
Restart-Service eturnal      # নাম আলাদা হলে Get-Service *eturnal* থেকে যে নাম আসে সেটা দিন
Get-Service *eturnal*
Get-Content "C:\Program Files\eturnal\log\eturnal.log" -Tail 30
```

লগে এমন লাইন আসা উচিত:

```
Relay IPv4 address: <পাবলিক-IP> (port range: 49160-49200)
Listening on 0.0.0.0:3478 (udp) (STUN/TURN)
Listening on 0.0.0.0:3478 (tcp) (STUN/TURN)
```

সার্ভিস চালু না হলে বা লগে নতুন কিছু না এলে প্রায় সবসময় `eturnal.yml`-এ ইন্ডেন্ট বা টাইপো ভুল। ধাপ ৪.২-এর সাবধানতাগুলো মিলিয়ে দেখুন।

পোর্ট শুনছে কিনা:

```powershell
Get-NetUDPEndpoint -LocalPort 3478
Get-NetTCPConnection -LocalPort 3478 -State Listen
```

---

## ধাপ ৭: বাইরে থেকে পরীক্ষা (Trickle ICE)

VM-এর বাইরের কোনো পিসিতে (সম্ভব হলে মোবাইল হটস্পটে) পরীক্ষা করুন।

### ৭.১ এক ঘণ্টার টেস্ট লগইন বানান (PowerShell)

```powershell
$secret = Read-Host "secret"          # ধাপ ৪.১-এর secret পেস্ট করুন
$user = [DateTimeOffset]::UtcNow.AddHours(1).ToUnixTimeSeconds().ToString() + ":test"
$h = [Security.Cryptography.HMACSHA1]::new([Text.Encoding]::UTF8.GetBytes($secret))
$pass = [Convert]::ToBase64String($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($user)))
"username: $user"; "password: $pass"
```

SyncApi ঠিক এভাবেই প্রতিটা কলের জন্য লগইন বানায়।

### ৭.২ Trickle ICE পেজ

1. Chrome-এ খুলুন: https://webrtc.github.io/samples/src/content/peerconnection/trickle-ice/
2. পুরোনো সার্ভারগুলো Remove করুন।
3. STUN or TURN URI: `turn:turn.sikkhaloy.com:3478?transport=udp`, username আর password ৭.১ থেকে বসিয়ে **Add Server**।
4. **Gather candidates** চাপুন।

ফলাফল:
- Type কলামে **`relay`** লেখা লাইন এসেছে, তাতে আপনার পাবলিক IP আর 49160–49200-এর একটা পোর্ট: TURN ঠিক আছে।
- শুধু `host`/`srflx` আসে, `relay` আসে না: secret মিলছে না, অথবা UDP 3478 বন্ধ। লগে `401` বা authentication লেখা থাকলে secret ভুল।
- `701` এরর: সার্ভারে পৌঁছাতে পারছে না। DNS, ফায়ারওয়াল (৫.১ আর ৫.২ দুটোই) দেখুন।

একই পরীক্ষা `turn:turn.sikkhaloy.com:3478?transport=tcp` দিয়েও করুন।

পরীক্ষা শেষে টেস্ট username/password কোথাও রাখবেন না, এক ঘণ্টা পর নিজেই বাতিল হয়ে যাবে।

---

## ধাপ ৮: SyncApi-তে বসানো

লাইভে `C:\inetpub\HybridApi\appsettings.Secrets.json` খুলুন। আগে থেকে যা আছে রেখে, শেষ `}`-এর আগে একটা কমা দিয়ে এই সেকশন যোগ করুন:

```json
  "NetCall": {
    "TurnUrls": [
      "turn:turn.sikkhaloy.com:3478?transport=udp",
      "turn:turn.sikkhaloy.com:3478?transport=tcp"
    ],
    "TurnSecret": "<ধাপ ৪.১-এর একই secret>"
  }
```

- TLS চালু করলে তালিকায় `"turns:turn.sikkhaloy.com:5349?transport=tcp"` যোগ করবেন।
- STUN আলাদা দিতে হবে না। কোড নিজেই `stun:turn.sikkhaloy.com:3478` আর গুগলের STUN যোগ করে।
- ঐচ্ছিক: `"RingSeconds": 45`, `"CredentialTtlMinutes": 180`।
- লোকালে পরীক্ষার সময় SyncApi প্রজেক্টের লোকাল `appsettings.Secrets.json`-এও একই সেকশন দিতে পারেন। একই TURN সার্ভার লোকাল আর লাইভ দুই জায়গা থেকেই কাজ করবে।

তারপর IIS-এ HybridApi অ্যাপ পুল রিসাইকেল (বা Visual Studio থেকে Publish) করুন। Publish-এর সময় `App_Data\firebase-adminsdk.json` আর `appsettings.Secrets.json` যেন মুছে না যায়।

---

## ধাপ ৯: আসল কল পরীক্ষা

1. অভিভাবকের ফোনে নতুন অ্যাপ (নেট কলসহ) ইনস্টল আর লগইন থাকতে হবে।
2. হাইব্রিডে ছাত্রের Guardian Contact পেজে «নেট কল» চাপুন।
3. প্রথমে ফোন Wi-Fi-তে, তারপর **মোবাইল ডাটায়** পরীক্ষা করুন। মোবাইল ডাটায় কথা শোনা গেলে TURN কাজ করছে।
4. কলের সময় লগে `Relayed ... KiB` লাইন দেখা যাবে:

```powershell
Get-Content "C:\Program Files\eturnal\log\eturnal.log" -Tail 50 | Select-String "Relayed|Accepting|401"
```

---

## সমস্যা ও সমাধান

| লক্ষণ | কী দেখবেন |
|---|---|
| সার্ভিস চালু হয় না | `eturnal.yml`-এ ইন্ডেন্ট/Tab/বড় হাতের key; লগ |
| Trickle ICE-এ `relay` আসে না | secret দুই জায়গায় একই কিনা; UDP 3478 দুই ফায়ারওয়ালেই খোলা কিনা |
| `relay` আসে কিন্তু কথা যায় না | UDP 49160–49200 InterCloud প্যানেলে খোলা কিনা; `relay_ipv4_addr` পাবলিক IP কিনা |
| Wi-Fi-তে চলে, মোবাইল ডাটায় না | Secrets-এ `TurnUrls`/`TurnSecret` নেই বা ভুল; অ্যাপ পুল রিসাইকেল হয়নি |
| লগে `Relayed 0 B (in 0 packets)` | রিলে পোর্টে বাইরে থেকে প্যাকেট আসছে না: ফায়ারওয়াল/পোর্ট ফরওয়ার্ড |
| রিবুটের পরে চলে না | সার্ভিস Startup type **Automatic (Delayed Start)** কিনা |

**NAT সম্পর্কে একটা কথা:** VM NAT-এর পিছনে থাকলে, দুই পাশই (স্কুলের পিসি আর অভিভাবকের ফোন) একসাথে এই একই TURN সার্ভারের রিলে নিলে সার্ভারকে নিজের পাবলিক IP-তে প্যাকেট পাঠাতে হয়। কিছু NAT এটা (hairpin/NAT loopback) দেয় না। সাধারণত একপাশ রিলে নিলেই কল হয়, তাই বেশিরভাগ কলে সমস্যা হয় না। তবু কিছু কলে কথা না গেলে InterCloud-কে "NAT loopback / hairpin" চালু আছে কিনা জিজ্ঞেস করুন, অথবা VM-এ সরাসরি পাবলিক IP নিন। (eturnal-এ এই বিষয়ে খোলা আলোচনা: https://github.com/processone/eturnal/issues/99)

## secret বদলানো

পরে secret বদলাতে চাইলে `eturnal.yml`-এ secret তালিকা হিসেবে দিন (নতুনটা আগে, পুরোনোটা পরে), সার্ভিস রিস্টার্ট করুন, `appsettings.Secrets.json`-এ নতুনটা বসান, কিছুদিন পর পুরোনোটা মুছে দিন:

```yaml
  secret:
    - "<নতুন-secret>"
    - "<পুরোনো-secret>"
```

## সূত্র

- eturnal ডকুমেন্টেশন: https://eturnal.net/documentation/
- উইন্ডোজ: https://eturnal.net/windows/ , ডাউনলোড: https://eturnal.net/download/windows/
- উইন্ডোজ config-এর উদাহরণ ও Delayed Start: https://github.com/processone/eturnal/issues/88
