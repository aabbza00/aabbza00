# ตั้ง Windows VPS ให้ Backtest ทำงานต่อเมื่อปิดคอมและปิดแชต

ชุดนี้เตรียมสำหรับ **Backtest เท่านั้น** ผ่าน cTrader CLI และ Windows Task Scheduler ไม่ใช้การเปิดแชตค้างไว้ในการรันงาน เมื่อเชื่อมต่อ VPS ครั้งแรกสำเร็จและทดสอบการรีสตาร์ตแล้ว เครื่อง VPS จะเป็นผู้รันคิวเอง

สถานะ Active ที่ผู้ให้บริการหมายถึงเครื่องถูกเปิดบริการแล้ว แต่ยังต้องเชื่อมต่อ ตรวจโปรแกรม และผ่าน Native smoke test ก่อนติดตั้ง Task ชุดไฟล์นี้เพียงอย่างเดียวไม่ได้เริ่มงานบน VPS ดูสถานะติดตั้งและรอบ GUI แรกที่ [VPS_ACCEPTANCE.md](VPS_ACCEPTANCE.md): ตรวจ Log/รายงาน GUI และ Metadata ของ CLI แล้ว ยังไม่ผ่านการรับรองการรัน CLI/Task

## สิ่งที่เตรียมให้

| ไฟล์ | หน้าที่ |
| --- | --- |
| `ops/windows-vps/New-VpsConfig.ps1` | สร้างค่าติดตั้งจากไฟล์ Build ที่ตรวจ Metadata แล้ว พร้อมตรวจ SHA-256 |
| `Initialize-Vps.ps1` | เตรียมพื้นที่ส่วนตัวและเก็บรหัส cTrader ด้วย Windows DPAPI |
| `Invoke-BacktestQueue.ps1` | รันคิวทีละงาน เก็บสถานะ และข้ามงานที่เสร็จแล้ว |
| `Register-VpsTask.ps1` | ติดตั้งงานหลังเปิดเครื่องและตรวจคิวทุก 15 นาที |
| `Get-VpsStatus.ps1` | ดูสถานะล่าสุด งานที่เสร็จ งานล้มเหลว และ Heartbeat |
| `queue.example.json` | รอบทดสอบสั้นหนึ่งรอบ และชุดเปรียบเทียบทุนจำลอง $500/$1,000 |

ตัวรันใช้คำสั่ง `backtest` ที่กำหนดไว้เท่านั้น ไม่มีคำสั่ง Demo forward, `run`, เปิด/ปิดออเดอร์ หรือปรับกลยุทธ์เอง ตัวบอทเดิมยังตรวจ `Account.IsLive` และค่าเริ่มต้น `Backtest Only = true` อยู่เหมือนเดิม

## 1. เลือกและเข้า VPS

เลือก Windows Server ที่ติดตั้ง PowerShell 7 และ cTrader CLI ปัจจุบันได้ เริ่มประเมินสเปกที่ **2 vCPU, RAM 4 GB, SSD 60–80 GB** สำหรับทดสอบทีละงาน แล้วใช้เวลาจริง/หน่วยความจำจากรอบสั้นตัดสินใจปรับขนาด สเปกนี้เป็นจุดเริ่มต้นของการประเมิน ไม่ใช่ผล Benchmark หรือการรับประกันเวลาทดสอบ

ตรวจยอดรวม Windows License, ภาษี และเงื่อนไขใช้ CPU ต่อเนื่องสำหรับ Backtest นอกเหนือจากราคาเครื่อง ถ้าเช่าเครื่องแล้วให้ตรวจสเปกและพื้นที่ว่างจริงก่อนเริ่มดาวน์โหลดข้อมูล Tick โดยยังไม่ต้องซื้อส่วนเพิ่มล่วงหน้า

เมื่อบริการขึ้น Active ให้ใช้ IP/ชื่อผู้ใช้จากหน้าบริการหรืออีเมลเปิดใช้งาน เปิด **Remote Desktop Connection** บนเครื่องของตนเอง แล้วกรอกรหัสผ่านที่หน้าต่างเข้าสู่ระบบโดยตรง ไม่ส่งรหัสผ่านเข้าแชต หากผู้ให้บริการให้พอร์ต RDP เฉพาะ ให้ใช้พอร์ตที่แจ้ง ไม่เดาพอร์ตเอง

ติดตั้งชุดนี้ด้วย Windows user เดียวที่จะเป็นเจ้าของ Task ตลอด เนื่องจากรหัสที่เข้ารหัสด้วย DPAPI ผูกกับ user/เครื่องนั้น ไม่มีการตั้ง Auto Login หรือปิดระบบความปลอดภัยของ Windows

## 2. เตรียมโปรแกรมและไฟล์

ทำบน VPS:

1. ติดตั้ง PowerShell 7 จาก Microsoft และ cTrader CLI จาก Spotware/แพ็กเกจทางการ ใช้ `winget install Spotware.cTrader.CLI` หาก Windows/WinGet ของเครื่องรองรับ หรือใช้ CLI จาก cTrader desktop รุ่นปัจจุบันตามคู่มือ Spotware
2. ตรวจ `ctrader-cli --version` และ `ctrader-cli --help` บน VPS ต้องทำงานได้ ไม่ใช้ CLI รุ่นเดิมที่เปิดแล้วตอบกลับผิดปกติ
3. เปิด [GitHub Actions](https://github.com/aabbza00/aabbza00/actions) เลือก Run ล่าสุดของสาขา `codex/xau-demo-v6-safety` ที่ตรวจผ่านทั้งหมด แล้วดาวน์โหลด Artifact ชื่อ `xau-demo-v6-build` โดยอาจต้องเข้าสู่ GitHub ก่อน ชุดใหม่รวมตัวบอท สคริปต์ และคู่มือใน ZIP เดียว แตกให้ `C:\XauDemo` มีโฟลเดอร์ `package`, `ops`, `docs`, `evidence` อยู่ตรงรากเดียวกัน ต้องมี `C:\XauDemo\ops\windows-vps\New-VpsConfig.ps1` และ `C:\XauDemo\package\cli\build-manifest.json` ห้ามใช้ไฟล์ส่วนตัวหรือ Artifact จาก Run อื่นมาแทนที่บางส่วน
4. สำหรับ CLI ให้ใช้ `package\cli\XauDemoBot.algo` และ `build-manifest.json` ที่มาคู่กัน เป็นไฟล์ .NET 6 จากแพ็กเกจ `cTrader.Automate 1.0.21` ที่ Build ผ่านและ CLI ทางการอ่าน Metadata สำเร็จ
5. ตรวจ metadata แบบไม่ใส่บัญชีด้วย `ctrader-cli metadata C:\XauDemo\package\cli\XauDemoBot.algo` และตรวจว่าค่าเริ่มต้นยังเป็น Backtest Only ไม่แก้พารามิเตอร์ระหว่างชุดทดสอบ

**ข้อจำกัดความเข้ากันได้:** เอกสาร CLI ปัจจุบันระบุ .NET 8 แต่แพ็กเกจ Build 1.0.21 ที่มีอยู่จริงปฏิเสธการสร้าง Algo สำหรับ .NET 8 (`CT0004`) จึงไม่ส่งไฟล์ .NET 8 ที่ไม่ผ่านการตรวจ CLI 5.10.6.0 ที่ตรวจใน CI อ่าน Metadata ของไฟล์ .NET 6 ได้ แต่การอ่าน Metadata ไม่ได้พิสูจน์ว่า Engine บน Windows VPS ทุกรุ่นจะรันทดสอบได้ ต้องผ่านรอบสั้นกับ CLI ที่ติดตั้งจริงก่อนตั้งเวลา ถ้า CLI นั้นปฏิเสธ Framework ให้หยุดที่ขั้นเตรียมเครื่องและแก้ความเข้ากันได้ก่อน ไม่มีการข้ามตัวตรวจ Framework หรือปลดข้อจำกัดของแพ็กเกจ

สคริปต์ไม่ดาวน์โหลดหรือติดตั้งโปรแกรมให้เองบนเครื่องที่ยังไม่ได้ระบุ และไม่ตั้งให้ดึงโค้ดใหม่ทับรุ่นที่กำลังทดสอบอัตโนมัติ

## ตรวจรอบสั้นผ่าน cTrader Desktop ก่อนเปิดคิว

เปิด `package\cli\XauDemoBot.algo` เพื่อนำเข้าบอท หากหน้าต่างหลังนำเข้าเสนอให้เริ่ม cBot ให้ปิดหน้าต่างนั้นก่อน: บัญชีที่เลือกในหน้าต่างเริ่มบอทอาจต่างจากบัญชี Demo บนแถบหลัก ห้ามกดเริ่มเมื่อแสดง Live

ใน Algo ค้นหา `XauDemoBot` แล้วเลือกอินสแตนซ์ **ในเครื่อง** ที่แสดง Demo จากรายการด้านซ้าย ตั้งสัญลักษณ์ `XAUUSD` และกรอบเวลา `m15` แล้วเปิดแท็บ **Backtesting** (ไม่ใช่ปุ่มเริ่ม cBot ที่ด้านซ้าย)

สำหรับรอบตรวจระบบ ตั้งวันที่ `01/11/2026` ถึง `01/12/2026`, เงินทุนเริ่มต้น `500`, Commission `30` แบบ USD ต่อปริมาณ USD 1 ล้าน และข้อมูล **Tick จากเซิร์ฟเวอร์** คง `Backtest Only = true`, Risk `0.5`, Daily Loss `2`, Peak DD `10` แล้วใช้ปุ่มเริ่มบนแถบ Backtesting ข้อมูล Tick ต้องดาวน์โหลดครั้งแรกและอาจใช้เวลาหลายนาที

เมื่อจบต้องตรวจบันทึกว่าเริ่มในโหมด Backtest จริง ไม่มี `BLOCKED` หรือ exception และบันทึกรายงานพร้อมการตั้งค่า จำนวนศูนย์ไม้ไม่ได้ยืนยันว่าระบบดี: ตรวจว่ามีสัญญาณถูกข้ามเพราะล็อตขั้นต่ำ/ต้นทุน หรือไม่มีสัญญาณในช่วงนั้นด้วย ผลรอบ GUI นี้ยังไม่ยืนยันว่า CLI และ Task Scheduler ทำงานได้ ต้องผ่านรอบ CLI และตรวจหลังรีบูตแยกกัน

## 3. สร้างค่าติดตั้งและเก็บรหัสบน VPS

เปิด PowerShell 7 ในโฟลเดอร์โค้ดบน VPS ใส่เส้นทาง CLI ที่พบจริง ตัวอย่างต่อไปนี้ให้แก้เฉพาะเส้นทาง CLI ตามเครื่อง:

```powershell
cd C:\XauDemo
.\ops\windows-vps\New-VpsConfig.ps1 -CliPath 'C:\actual\path\ctrader-cli.exe'
.\ops\windows-vps\Initialize-Vps.ps1 -ConfigPath .\ops\windows-vps\config.local.json
```

ตัวแรกถาม cTrader ID และเลขบัญชี Demo บน VPS และดึง SHA-256 จาก Build manifest ตัวที่สองถามรหัส cTrader ID แบบซ่อนตัวอักษรบน VPS **ไม่ต้องส่งรหัส cTrader หรือ Windows มาในแชต ไม่ใส่ใน GitHub**

ค่าเริ่มต้นเก็บข้อมูลส่วนตัวใต้ `C:\XauDemo-data` โฟลเดอร์นี้ต้องเป็นโฟลเดอร์ใหม่/ว่างของงานโดยเฉพาะ สคริปต์จะไม่เปลี่ยนสิทธิ์โฟลเดอร์อื่นที่มีข้อมูลอยู่ รหัสที่เก็บถาวรเป็น DPAPI ส่วน CLI ต้องอ่านไฟล์ข้อความชั่วคราวในโฟลเดอร์ส่วนตัวระหว่างรัน จากนั้นตัวรันลบไฟล์นั้นเมื่อจบ/ล้มเหลว หากเครื่องดับกะทันหัน รอบถัดไปล้างเฉพาะไฟล์ชั่วคราวของงานนี้หลังได้ Lock แล้ว ผู้ดูแลเครื่องระดับ Administrator ยังมีสิทธิ์ควบคุมเครื่องได้

ไฟล์ `config.local.json`, `.pwd`, `.dpapi`, รายงาน และ Log เป็นข้อมูลส่วนตัว ไม่ถูกส่งขึ้น Repository จากชุดนี้

## 4. ยืนยัน Demo แล้วทดสอบรอบสั้นก่อนตั้งเวลา

ดูบัญชีใน cTrader ว่าติดป้าย **Demo** และเลขตรงกับ `config.local.json` จากนั้นแก้เฉพาะสองค่านี้ในไฟล์ Local บน VPS:

```json
"enabled": true,
"demoAccountConfirmed": true
```

เลขบัญชีถูกใช้เพื่อเข้าถึงข้อมูลโบรกเกอร์ในการทดสอบ ตัวคุมฝั่ง C# ยังปฏิเสธ Live โดยไม่มีสวิตช์ปลดล็อก ตัวรันไม่ใช้ `.cbotset` หรือรับ Extra CLI flags ที่อาจเปลี่ยนโหมดคำสั่ง

```powershell
.\ops\windows-vps\Invoke-BacktestQueue.ps1 -ConfigPath .\ops\windows-vps\config.local.json -PlanOnly
.\ops\windows-vps\Invoke-BacktestQueue.ps1 -ConfigPath .\ops\windows-vps\config.local.json
.\ops\windows-vps\Get-VpsStatus.ps1 -ConfigPath .\ops\windows-vps\config.local.json
```

รอบที่สั่งด้วยมือจะเลือกงานแรกที่ยังไม่สำเร็จ เริ่มด้วยเดือนพฤศจิกายน 2026 ทุนจำลอง $500 ให้ตรวจ Native HTML/JSON และ Log ว่าบอทเริ่มทำงานจริง ไม่ติดคำว่า `BLOCKED`/ข้อผิดพลาด ตั้ง Symbol เป็น XAUUSD, M15, Tick และ Commission USD 30 ต่อ USD 1 ล้านของปริมาณ ตามแผนเปรียบเทียบเดิม ตัวรันไม่ใส่ Spread override และบันทึกผลค่าธรรมเนียม/Swap ตามที่ Engine ให้ ต้องตรวจพฤติกรรม Spread/Swap จริงจากรอบสั้นของ CLI รุ่นที่ติดตั้งก่อนยอมรับชุดยาว

ทุกช่วงเริ่มทุนใหม่ ไม่บวกกำไรของแต่ละช่วงเป็นพอร์ตต่อเนื่อง ช่วงปี 2024–2026 เคยถูกเปิดดูในงานวิจัยเดิมแล้ว จึงเป็นข้อมูลเปรียบเทียบ ไม่ใช่ Holdout ใหม่

## 5. ตั้งให้รันเองโดยไม่ต้องเปิด RDP/แชต

หลังรอบสั้น Native ผ่านการตรวจแล้ว:

```powershell
.\ops\windows-vps\Register-VpsTask.ps1 -ConfigPath .\ops\windows-vps\config.local.json -WhatIf
.\ops\windows-vps\Register-VpsTask.ps1 -ConfigPath .\ops\windows-vps\config.local.json
```

ครั้งติดตั้งจริงจะถามรหัส **Windows user ของ VPS** ผ่านหน้ารับ Credentials ในเครื่องนั้น เพื่อให้ Task ใช้ Password logon และทำงานได้เมื่อ user ไม่ได้เปิด session อยู่ ใช้ user เดียวกับที่สร้าง DPAPI ไม่ใช้ SYSTEM และไม่ขอรหัสผ่านในแชต

Task มี Trigger หลังเปิดเครื่อง 2 นาที และตรวจคิวทุก 15 นาที ใช้ `IgnoreNew` บวก Exclusive file lock เพื่อกันรันซ้อน รันทีละหนึ่งงาน/ครั้ง งานหนึ่งมี Timeout สูงสุด 6 ชั่วโมง และลองได้รวมไม่เกิน 3 ครั้ง Task ไม่ตั้งเป็น Auto Login หรืออาศัยหน้าจอ cTrader เปิดอยู่

ทดสอบหนึ่งรอบด้วย `Start-ScheduledTask -TaskName 'XAU-Demo-Backtest'` จากนั้นรีสตาร์ต VPS จริงหนึ่งครั้ง กลับมาดู `Get-VpsStatus.ps1`, Task Scheduler Last Run Result และรายงานใน `C:\XauDemo-data\runs` ให้ยืนยันว่ารันต่อได้ก่อนปล่อยทิ้งไว้ ปิดหน้าต่าง RDP/ปิดคอมที่บ้านได้หลังตรวจนี้ โดย VPS ต้องยังเปิดและมีเครือข่ายอยู่

## หยุดชั่วคราว ตรวจงาน และจัดเก็บผล

สร้างไฟล์ `C:\XauDemo-data\PAUSE` เพื่อพักงาน ตัวรันตรวจไฟล์นี้ทั้งก่อนเริ่มและระหว่างทำงาน ถ้ากำลัง Backtest จะหยุด Process ของรอบนั้น เก็บเป็นรอบล้มเหลวและนับเป็นหนึ่ง Attempt เก็บไฟล์ PAUSE ไว้จนกว่าจะพร้อมรันต่อ แล้วลบเฉพาะไฟล์นี้ด้วยมือ หรือปิด Task ใน Task Scheduler เพื่อพักการเรียกงานทั้งหมด

Heartbeat เก่ากว่า 20 นาทีเป็นสัญญาณให้ตรวจ VPS/Task งานที่ครบ 3 ครั้งแต่ยังล้มเหลวต้องตรวจเหตุผลด้วยมือ ไม่วนลองไม่สิ้นสุด เมื่อครบคิว ตัวรันจะอยู่สถานะ Idle และไม่ทดสอบช่วงเดิมซ้ำจนกว่าจะเพิ่มงาน/เปลี่ยนรุ่นที่ตรึงไว้โดยตั้งใจ

แต่ละ Attempt เก็บ Log, HTML, JSON, `attempt.json`, `evidence.json` และ SHA-256 แยกกัน ไม่เขียนทับหลักฐานเดิม งานที่ค้างตอนเครื่องดับจะลอง Attempt ถัดไปเมื่อกลับมารัน ถ้าเหลือสิทธิ์ลอง ค่าบัญชีและรายงานถูกเก็บเฉพาะ VPS ตามค่าเริ่มต้น สำรองโฟลเดอร์ `runs` ไปพื้นที่ส่วนตัวที่เฟิ้ลเลือกก่อนย้าย/เลิกใช้เครื่อง การเก็บบนดิสก์ VPS เดียวไม่ใช่ Backup ข้ามเครื่อง

`completed` หมายถึง CLI จบและสร้างรายงานได้ **ไม่ได้หมายความว่ากลยุทธ์ผ่านเกณฑ์กำไร** `researchVerdict` ยังคง `not-evaluated` ต้องตรวจเกณฑ์ PF/จำนวนเทรด/DD และต้นทุนตาม DEMO_RUNBOOK ก่อนตัดสินใจ Demo forward ตัวรันไม่เปลี่ยนกลยุทธ์ เลือกค่าที่กำไรดีที่สุด หรือส่งรายงานออกอัตโนมัติ

## หลักฐานและข้อจำกัดการตรวจ

ชุดทดสอบ Windows ใช้ CLI จำลอง บัญชีสมมติ และรหัสสมมติ ตรวจเรื่อง DPAPI, การรักษาข้อความใน ArgumentList, Lock, Resume, Retry, Timeout, Report validation และ XML ของ Task ไม่ได้ติดตั้ง Task จริงบนเครื่องผู้ใช้ และไม่ได้สร้างผล Broker Tick Backtest ส่วน CI แยก Build กับแพ็กเกจ cTrader จริง และตรวจ Metadata ของไฟล์ .NET 6 ด้วย CLI ทางการแบบไม่ใส่ Credentials

เอกสารทางการที่ตรวจขณะออกแบบ:

- [Spotware: ติดตั้ง CLI และข้อกำหนด .NET 8](https://help.ctrader.com/ctrader-cli/setup/)
- [Spotware: Backtest, คำสั่ง Batch และรายงาน](https://help.ctrader.com/ctrader-cli/cbots/)
- [Spotware: รูปแบบวันที่และ Authentication](https://help.ctrader.com/ctrader-cli/use-commands/)
- [Spotware: CLI flags](https://github.com/spotware/CLI-references)
- [Microsoft: Task registration และ Password logon](https://learn.microsoft.com/en-us/powershell/module/scheduledtasks/register-scheduledtask)

ระบบนี้ทำให้ **โปรแกรมรันทดสอบ** ทำงานต่อได้โดยไม่ต้องมีแชตเปิดอยู่ การอ่านผล วิเคราะห์ และแก้กลยุทธ์เป็นงานในรอบถัดไปซึ่งต้องอาศัยผลทดสอบจริง
