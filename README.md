# XAU/USD cTrader Demo research bot

รุ่นทดลอง V6 สำหรับ **XAUUSD / M15 / บัญชี Demo เท่านั้น** ยังไม่มีผล Market Backtest ของรุ่นนี้ และยังไม่พิสูจน์ว่ากลยุทธ์ทำกำไร

เริ่มจาก Repository ว่าง โดยอ้างอิงกติกาความเสี่ยงและรายงานงานเดิมที่อ่านได้ ไม่ใช่การแก้ซอร์ส V5 โดยตรง: ZIP ต้นฉบับ V5 ยังดึงมาไม่ได้ในสภาพแวดล้อมนี้ รายงานเดิมระบุว่ายังไม่มีชุดกลยุทธ์ผ่านเกณฑ์ จึงไม่ยกผลเดิมเป็นผลของ V6

## ระบบที่เขียน

- Trend pullback: EMA50/200, RSI14, Stochastic 9-3-3 ใช้แท่งปิดแล้ว
- SL 1.5 Wilder ATR14, TP 2R, ไม่เพิ่มล็อตแก้มือ
- เสี่ยงสูงสุด 0.5% ต่อออเดอร์, ขาดทุนรายวัน 2% ตามวันไทย, Peak Equity DD 10%
- รวมค่าธรรมเนียมและเผื่อ spread/slippage ในการประเมินขนาดออเดอร์ ไม่ปัดล็อตขึ้น
- ไม่เปิดเพิ่มเมื่อมีสถานะหรือ Pending Order ใด ๆ ในบัญชี
- บันทึกตัวป้องกันความเสี่ยงและแท่งที่พยายามส่งคำสั่งก่อนส่งออเดอร์
- เมื่อสั่งปิดไม่สำเร็จ ยังคงลองปิดผ่าน Tick/Timer และคงสถานะหยุดเปิดออเดอร์
- ปฏิเสธบัญชี Live ในโค้ดโดยไม่มีสวิตช์ปลดล็อก ค่าเริ่มต้น `Backtest Only = true`

ขีดจำกัดขาดทุนเป็นจุดสั่งปิด ไม่ใช่การรับประกันเพดานขาดทุนเมื่อเกิด gap, slippage, ค่าธรรมเนียม หรือระบบขัดข้อง

## ไฟล์และการใช้งาน

- [โค้ด cBot](src/XauDemoBot/XauDemoBot.cs) และ [Risk/Signal Core](src/XauDemoBot/TradingCore.cs)
- [วิธี Build, Backtest และ Demo](docs/DEMO_RUNBOOK.md)
- [เงื่อนไขกลยุทธ์และข้อจำกัด](docs/DESIGN.md)
- [บันทึกการตรวจสอบ](docs/VALIDATION.md)
- [ชุดติดตั้ง Windows VPS และ Backtest ตามเวลา](docs/WINDOWS_VPS.md)

เมื่อมี .NET SDK และอินเทอร์เน็ต:

```powershell
dotnet run --project tests/XauDemoBot.Tests -c Release
dotnet build src/XauDemoBot/XauDemoBot.csproj -c Release -p:AlgoPublish=false
```

ถ้ามี PowerShell 7 แต่ไม่มี SDK สามารถคอมไพล์และรันชุดทดสอบ C# แบบ Offline ได้:

```powershell
pwsh -NoProfile -File scripts/Test-Offline.ps1
```

การทดสอบ Offline ใช้ cTrader test double ที่แยกจากโปรเจกต์จริง จึงไม่ใช่ Native Build หรือ Market Backtest ส่วน GitHub Actions แยกขั้นทดสอบ Offline และ Build กับ `cTrader.Automate 1.0.21` จริงไว้อย่างชัดเจน

Native Build ครั้งแรกผ่านแล้ว ดู [หลักฐานการรัน](https://github.com/aabbza00/aabbza00/actions/runs/48988608636) และเลือกผล Actions ของ commit ล่าสุดสำหรับไฟล์ `XauDemoBot.algo` พร้อม SHA-256 โครงการตั้ง `AlgoPublish=false` จึงไม่คัดลอกไฟล์ไปติดตั้งอัตโนมัติ

มีชุด Windows VPS ที่ตั้งคิว Backtest ให้รันหลังเปิดเครื่อง/ทุก 15 นาที พร้อมไฟล์ Build .NET 6 ที่ CLI ทางการอ่าน Metadata ได้ Artifact ใหม่ `xau-demo-v6-build` รวมบอท สคริปต์ และคู่มือไว้ใน ZIP เดียว ชุดนี้ยังต้องผ่าน Native smoke test บน VPS จริงก่อนเปิดใช้งานตามเวลา เอกสาร CLI ที่ระบุ .NET 8 ไม่ตรงกับแพ็กเกจ Build ที่ตรึงไว้ จึงไม่ส่งไฟล์ .NET 8 ที่ Build ไม่ผ่าน ค่าเริ่มต้นยังปิดไว้ และการเตรียมไฟล์ยังไม่ได้ติดตั้ง Task หรือเริ่มงานบน VPS
