# Review Phase 02 — Import (adversarial, read-only)

Ngày: 2026-11-30 · Phạm vi: `ClaudeImportPlanner`, `ClaudeImporter`, `ClaudeJsonRewriter`, `ClaudePorter` (Plan/Apply, version), `PathMapper`, `TranscriptComparer`, `AtomicFileWriter`, `BackupWriter`, `PackageEntryGuard`, contracts, CLI `import`, tests.
Baseline: `dotnet test` 78/78 pass. Probe chạy thật (console app trong scratchpad, data sandbox trong `%TEMP%\csp-probe`, không đụng data thật).

## Tóm tắt

Phần an toàn cốt lõi đã chắc: zip-slip bị chặn (mọi entry qua `SafeRelative`, session id qua `IsSafeFileName`), re-plan trước khi ghi, có backup, ghi qua temp + move, mặc định dry-run. Chưa thấy đường nào ghi đè transcript local mà không có backup.

Vấn đề lớn nhất là việc re-serialize dòng transcript. Nó làm đổi byte nội dung chat (emoji, ký tự điều khiển), nên khi đưa session đi rồi đưa về (A→B→A) thì luôn bị coi là **Diverged**, và luồng EXTENDED cho trường hợp này không chạy được. Còn 2 lỗi làm mất hoặc ghi đè dữ liệu local (được backup cứu): (1) dòng cuối hợp lệ nhưng thiếu `\n`, (2) file memory `.imported-*` lần trước bị ghi đè. Ngoài ra `--conflict copy` không idempotent, và dòng có lone surrogate làm crash import.

## Critical

### C1. Re-serialize dòng transcript làm đổi byte chat content → round-trip A→B→A luôn Diverged
- `ClaudeJsonRewriter.cs:224-239` (`JsonNode.Parse` + `JsonSerializer.SerializeToUtf8Bytes` cho cả dòng).
- Probe (đã chạy):
  - `"\u001b[31m"` (JS `JSON.stringify` viết hex thường) → `"\u001B[31m"`
  - emoji 🚀 (ngoài BMP) → `"\uD83D\uDE80"`. `UnsafeRelaxedJsonEscaping` vẫn escape mọi ký tự ngoài BMP, trái với ý spec "không escape Unicode".
  - `\/` → `/`, `\u00e9` → `é`.
- Kịch bản: máy A export → máy B import (dòng có `cwd` bị re-serialize) → làm tiếp trên B → export từ B → import về A. Probe `TranscriptComparer.Compare(orig, back)` trả **`Diverged`, common=0**: các dòng prefix trên A là byte gốc do Claude ghi, còn bản về là bản đã re-serialize 2 lần. Mọi dòng user/assistant đều có `cwd` top-level, nên chỉ cần một tool output có ANSI color hoặc một emoji là session sẽ thành ConflictSkipped (hoặc thành bản copy trùng nếu dùng `--conflict copy`). Không mất dữ liệu, nhưng use case chính "làm tiếp ở máy kia rồi mang về" bị hỏng. Ngoài ra nội dung chat trên dòng đó cũng không còn giữ nguyên byte.
- Fix: thay đúng giá trị string của 4 field top-level ngay trên byte. Dùng `Utf8JsonReader` ở depth 1 để lấy `TokenStartIndex` và độ dài token của giá trị, rồi ghép lại `raw[..start] + JSON-escape(mapped) + raw[end..]`, escape tối thiểu kiểu JS (`\\`, `"`, ký tự điều khiển viết hex thường). Phần còn lại của dòng giữ nguyên byte. Map ngược B→A khi đó trả lại đúng byte gốc. Cần thêm test round-trip có ESC, emoji và lone surrogate.

## Important

### I1. Dòng cuối local hợp lệ nhưng thiếu `\n` bị mất khỏi file live (chỉ còn trong backup), verify vẫn báo intact
- `ClaudeImportPlanner.cs:70` dùng `SharedFileReader.ReadCompleteLinesAsync` (`SharedFileReader.cs:26-37`). Hàm này cắt tail **vô điều kiện**, trong khi spec ghi "bỏ qua dòng cuối dở dang *nếu không parse được*". `TranscriptComparer.SplitLines` cũng bỏ tail.
- Probe (bước 2): B append một record JSON hoàn chỉnh nhưng không có `\n`, A làm tiếp. Kết quả `Extended`, và `B still has B-only-record: False`. `VerifyAsync` (`ClaudeImporter.cs:142`) so trên snapshot đã cắt tail nên vẫn đếm là intact.
- Fix: nếu tail parse được JSON thì coi là một dòng khi so sánh. Nếu tail khác rỗng mà incoming không chứa nó làm prefix thì xếp `Diverged`. Hoặc đơn giản hơn: local có tail khác rỗng thì không bao giờ cho `Extended`.

### I2. Lone surrogate trong transcript → `JsonException` thoát ra ngoài, cả lần import bị chặn
- `ClaudeJsonRewriter.cs:239`: `catch (JsonException)` ở dòng 213 chỉ bọc phần `JsonDocument`, còn lúc serialize thì nằm ngoài. Probe: dòng `"cut \ud83d"` (JS stringify viết lone surrogate đúng dạng này, hay gặp khi output bị cắt giữa cặp surrogate) ném `System.Text.Json.JsonException: The object or value could not be serialized`. Probe end-to-end (bước 5) xác nhận lỗi thoát khỏi `PlanImportAsync` mà không phải `PorterException`, nên CLI in ra "Lỗi không mong đợi" kèm stack.
- Duplicate key (`{"x":1,"x":2}`) → `ArgumentException` (probe), cũng không được bắt. Ở desktop entry (`ClaudeImportPlanner.cs:257`) cũng chỉ bắt `JsonException`, và probe cho thấy `RewriteDesktopEntry` ném `ArgumentException`.
- Fix: làm theo C1 (sửa trên byte) thì hết cả hai lỗi. Tối thiểu cần bắt mọi exception khi rewrite, giữ nguyên dòng đó và cảnh báo.

### I3. `--conflict copy` không idempotent: mỗi lần import lại tạo thêm một bản copy và một mục sidebar
- `ClaudeImportPlanner.cs:171` dùng `Guid.NewGuid()`. Lần sau planner vẫn tra theo `entry.SessionId` gốc, gặp lại bản local rẽ nhánh nên lại ra `ConflictCopied` với GUID mới. Re-plan trong Apply (`ClaudeImporter.cs:47-49`) chỉ so `(SessionId, Action)` nên không phát hiện. Bấm Apply 2 lần với cùng một plan cũng ra 2 bản copy.
- Probe (bước 3): import cùng package 2 lần → `ConflictCopied:f7f3f84c`, rồi `ConflictCopied:b3f0c4c0`, thư mục có 3 transcript. Điều này trái với spec "Import 2 lần → lần 2 toàn UNCHANGED". Thêm nữa, `NewSessionId` hiện trong dry-run không bao giờ là id thật được ghi.
- Fix: id xác định, ví dụ UUIDv5 từ (sessionId gốc, sha256 của incoming). Trước khi copy, kiểm tra `localById[newId]`: Identical thì `Unchanged`, local là prefix thì `Extended` trên bản copy.

### I4. Memory conflict lần 2 (cùng máy nguồn, cùng ngày) ghi đè file `.imported-*` của lần trước
- `ClaudeImportPlanner.cs:296-305`: `alt` đã tồn tại mà khác nội dung thì `Overwrites: File.Exists(alt)` và ghi đè (có backup). File này là bản user chưa gộp, nên ghi đè trái nguyên tắc "chỉ thêm".
- Probe (bước 4): sau lần 1 alt = "A v2", sau lần 2 alt = "A v3", vẫn chỉ 1 file.
- Fix: thêm hậu tố `-2`, `-3`… cho tới khi gặp tên chưa có hoặc gặp file trùng nội dung. Không bao giờ ghi đè.

### I5. Đường dẫn đích lấy theo chuỗi user gõ chứ không theo casing thật của project local → mọi session thành Diverged
- `ClaudeImportPlanner.cs:53-61`: `localProjectPath` lấy từ target của mapping (giữ nguyên casing user gõ). `FindProjectAsync` khớp không phân biệt hoa/thường nên vẫn tìm ra project, nhưng mapper vẫn rewrite `cwd` theo chuỗi user gõ. Ví dụ `--target d:\work\proj` trong khi Claude ghi `D:\Work\Proj`: dòng đầu đã khác byte nên ra `Diverged` (ConflictSkipped, hoặc copy trùng). Đây là suy luận từ code, cùng cơ chế byte-compare với C1.
- Fix: khi `existing` khác null, thay target của root mapping bằng `existing.ProjectPath` (casing do Claude ghi).

### I6. Crash hoặc IO lỗi giữa chừng → file phụ cũ (subagents, tool-results) không bao giờ được cập nhật ở lần chạy lại
- Thứ tự write: transcript (`ClaudeImportPlanner.cs:161`) đi trước file phụ (`:189-204`), và `ClaudeImporter.cs:80-85` ghi đúng theo thứ tự đó. Nếu lỗi xảy ra sau khi đã ghi transcript `Extended`, lần chạy lại thấy transcript `Unchanged` nên `overwriteAux=false` (`:188`). Kết quả là file phụ khác nội dung bị giữ nguyên bản cũ mãi mãi, chỉ file phụ còn thiếu mới được copy. Không có cơ chế resume hay restore. Thông báo "Có thể khôi phục từ file backup" thì không có công cụ đi kèm.
- Fix: ghi file phụ trước, transcript chính sau cùng (làm commit marker). Ngoài ra, với file phụ `.jsonl` (subagent) nên áp quy tắc prefix riêng thay vì "khác thì ghi đè nếu Extended". Hiện tại subagent local được ghi đè mà không kiểm tra prefix (`:333-336`).

### I7. `--force` + `--claude-dir` vẫn ghi vào sidebar Claude Desktop **thật** mà không kiểm tra process
- `Program.cs:116-120` chỉ đòi có `--claude-dir`. `ClaudePaths.Detect(cliRoot, null)` (`ClaudePaths.cs:23-42`) vẫn lấy desktop root thật `%LOCALAPPDATA%\Claude-Data\...`. Vậy `csp import --claude-dir X --force --apply` sẽ tạo `local_*.json` trong bucket thật khi Desktop có thể đang chạy, và Desktop có thể ghi đè hoặc giữ state cũ.
- Fix: `--force` phải đi kèm cả `--claude-dir` lẫn `--desktop-dir`, và cả hai phải nằm ngoài thư mục dữ liệu mặc định.

### I8. Kiểm tra process chỉ bắt `claude.exe`
- `ClaudePorter.cs:73-88` dùng `GetProcessesByName("claude")`. Claude Code cài qua npm chạy dưới tên `node.exe` (qua `claude.cmd`), nên check sẽ báo "không chạy" dù CLI đang mở và có thể append vào transcript sắp bị ghi đè. Đây là suy luận, cần xác minh trên máy user. Thêm một khoảng hở nhỏ: check chạy trước re-plan và backup chứ không ngay trước lúc ghi (`ClaudeImporter.cs:34-46`).
- Fix: kiểm tra thêm `node.exe` có command line chứa `claude-code`/`@anthropic-ai` (qua WMI `Win32_Process.CommandLine`), hoặc thử mở transcript sắp ghi với `FileShare.None`. Gọi lại check ngay trước vòng ghi.

### I9. Session `Unchanged` không bao giờ được thêm mục sidebar → kịch bản đổi tài khoản Desktop cùng máy không làm được gì
- `ClaudeImportPlanner.cs:206` chỉ gọi `PlanDesktopAsync` cho Added/Extended/ConflictCopied. Test `H_AccountSwitchSameMachine_IdentityMapping_AddsSidebarEntryToOtherBucket` (`ClaudeImportTests.cs:181-196`) có tên nói "Adds" nhưng lại assert `Empty`. Tương tự, nếu lần import đầu không có bucket (Desktop chưa cài) hoặc chọn nhầm bucket thì không còn cách nào thêm sidebar.
- Fix: gọi `PlanDesktopAsync` cho mọi action trừ ConflictSkipped. Hàm này vốn đã bỏ qua khi bucket có `cliSessionId` trùng và tôn trọng `deleted_`. Sửa lại test H.

## Minor

- **M1** `PathMapper.cs:53-57`: target là drive root (`E:\A` ⇒ `D:\`) cộng với giá trị có `\` cuối cho ra `D:\\` (probe). Nên bỏ phần thêm separator khi `result` đã kết thúc bằng `\`.
- **M2** `PathMapper.cs:76-85`: target nằm dưới source (`E:\A` ⇒ `E:\A\B`) khiến `IsUnderSource(E:\A\B\x)` = true (probe). Verify sẽ báo "còn sót", và CLI trả exit 1 (`Program.cs:167`) dù import đúng. Nên bỏ qua giá trị đã nằm dưới target của chính mapping đó.
- **M3** `PathMapper`/`PathText.Normalize`: `\\?\UNC\srv\share\p` thành `UNC\srv\...` nên không map được (probe). `IsUnderSource` đòi có `:\`, nên path UNC và path kiểu `/e/...` không bao giờ được đếm là còn sót. `Normalize` còn `Trim()` khoảng trắng đầu và cuối của giá trị (probe `" E:\A\x"` → `D:\B\x`).
- **M4** Spec yêu cầu "cwd không khớp map → liệt kê trong report" nhưng chưa làm. `RemainingSourcePaths` thực chất luôn bằng 0 vì chỉ đếm path nằm dưới source đã map, tức là phép kiểm tra tự đúng (trừ M2). Nên thêm warning liệt kê các `cwd` tuyệt đối không thuộc map nào (ví dụ fixture `C:\Temp\scratch-old`).
- **M5** Version: `CheckVersions` (`ClaudeImportPlanner.cs:402-419`) chỉ xét `manifest.AgentVersions`. Spec yêu cầu xét cả version trên máy đích. `GetEnvironmentStatusAsync` có tính `ImportSupported` nhưng không dùng nó để chặn trong Plan hay CLI.
- **M6** Tên desktop entry trong package không được kiểm tra (`ClaudeImportPlanner.cs:237`). Một package bất thường có thể tạo `foo.json` hoặc `.json` trong bucket. Không phải zip-slip nhưng là rác, nên kiểm tra theo `^local_[0-9a-f-]{36}$`. Marker `deleted_` chỉ check `File.Exists`; định dạng marker mới là suy luận, nên check thêm `Directory.Exists`. Nếu `local_X.json` có sẵn mà không đọc được (ReadEntries bỏ qua) thì sinh id mới, dẫn tới mục trùng.
- **M7** `AtomicFileWriter.cs:15-23`: `FlushAsync` không flush xuống đĩa (nên dùng `Flush(true)`), nên mất điện có thể để lại file 0 byte sau khi move. Write `Overwrites=false` vẫn dùng `File.Move(overwrite: true)`; nên dùng `overwrite:false` để bảo đảm invariant (nếu file xuất hiện sau re-plan thì sẽ fail thay vì ghi đè không backup).
- **M8** Bộ nhớ: planner giữ toàn bộ transcript local của project (`:67-72`, kể cả session không có trong package) cộng toàn bộ nội dung write trong RAM. Apply build lại từ đầu, rồi verify đọc lại tất cả lần nữa. Với project 169 MB thì peak RAM gấp vài lần. Nên chỉ snapshot session có trong package; các session khác chỉ cần giữ sha256. `ReadEntryAsync` (`:463`) cấp phát trước theo `entry.Length` trong header zip (không đáng tin) → package độc có thể gây OOM.
- **M9** `FindProjectAsync` fallback (`ClaudeProjectScanner.cs:101-102`) có thể trả về folder không khớp `Encode(target)` (project đã đổi tên hoặc chuyển chỗ). Import khi đó ghi vào folder mà `claude --resume` ở cwd đích không đọc tới.
- **M10** Copy mode: title chỉ được thêm hậu tố ở desktop entry; với session chỉ có CLI thì `custom-title` trùng y hệt bản gốc. Đường dẫn `...\<oldId>\tool-results\...` trong chat content vẫn trỏ id cũ (do thiết kế, nhưng nên ghi chú lại).
- **M11** CLI: `--conflict` gõ sai (ví dụ `cpy`) bị âm thầm hiểu thành Skip. Nên báo lỗi khi giá trị không phải `skip`/`copy`. `VerifyAsync` đọc file có thể ném `IOException` không được bọc thành `PorterException`. `entry.Files[0]` sẽ ném `IndexOutOfRange` nếu manifest có danh sách file rỗng.

## Đã kiểm tra, không thấy lỗi
- Zip-slip: `ValidateEntries` và `SafeRelative` chặn `..`, `\`, `:`, segment rỗng, ký tự không hợp lệ. Session id bị chặn separator, file-history và subagent map theo `targetId`. Test có sẵn đã có `ZipSlipEntry_IsRejected`.
- Transcript local chỉ bị ghi khi `IncomingExtendsLocal`, file bị ghi đè luôn có trong backup zip (tính tại thời điểm apply). Session local không có trong package thì không bị đụng.
- Cancellation: chỉ check trước khi bắt đầu ghi; khi đã ghi thì dùng `CancellationToken.None`.
- Re-plan: chạy lại trên trạng thái đĩa hiện tại. Nếu action thay đổi thì từ chối. Writes lấy từ re-plan nên không ghi theo dữ liệu cũ.
- Copy mode: `sessionId` top-level của transcript và subagent được thay, folder session và file-history đổi tên, mọi string bằng id cũ trong desktop entry (kể cả `lastAssistantCliSessionId`) được thay.
- Desktop entry đã có cùng `cliSessionId` trong bucket thì không bị sửa. Tên trùng thì sinh `local_<uuid>` mới.

## Test còn thiếu
Round-trip A→B→A có ESC, emoji, lone surrogate và duplicate key (C1, I2). Tail local hợp lệ mà thiếu `\n` (I1). Import `--conflict copy` 2 lần (I3). Memory conflict lần 2 (I4). Target khác casing (I5). Extended có subagent hoặc tool-results khác nội dung, và lỗi giữa chừng rồi chạy lại (I6). Marker `deleted_`, entry đã tồn tại, trùng tên `local_`, `CreateDesktopEntries`. PathMapper: drive root, target nằm dưới source, UNC/`\\?\UNC`, `\` cuối.

## Câu hỏi còn mở
- Định dạng thật của marker `deleted_` (file hay folder, có extension không) mới là suy luận.
- Tên process của Claude Code cài qua npm và của Claude Code nhúng trong Desktop trên máy user.

**Status:** DONE_WITH_CONCERNS
**Summary:** Zip-slip, backup trước khi ghi, ghi atomic và việc không xoá session local đều đạt. Có 1 lỗi critical (re-serialize làm round-trip luôn Diverged và đổi byte chat) và 9 lỗi important, trong đó 2 lỗi làm mất hoặc ghi đè dữ liệu local (dòng cuối thiếu `\n`, file memory `.imported`; cả hai còn trong backup), cộng với `--conflict copy` không idempotent và crash khi gặp lone surrogate. Các lỗi chính đều đã tái hiện bằng probe.
**Concerns/Blockers:** Nên sửa C1, I1-I4 trước khi dùng với dữ liệu thật. I8 (tên process) cần xác minh trên máy thật.
