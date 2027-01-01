# SqlSense cho SSMS 22 — Hướng dẫn cài đặt và sử dụng

SqlSense là extension cho **SQL Server Management Studio 22** (x64): gợi ý T-SQL theo schema, tự động sinh code
(alias, điều kiện JOIN, INSERT/EXEC, mở rộng `SELECT *`, snippet), định dạng SQL an toàn, gập code theo cấp như
VS Code, xuất kết quả ra Excel /
INSERT và tô màu cửa sổ truy vấn theo server/database.

Bản online của tài liệu này (có tìm kiếm): <https://dathoang.github.io/SqlSense/vi/huong-dan/>
(tiếng Anh: <https://dathoang.github.io/SqlSense/user-guide/>)

---

## 1. Cài đặt

### 1.1 Yêu cầu

| | |
|---|---|
| Hệ điều hành | Windows 10/11 x64 |
| SSMS | **SQL Server Management Studio 22** (bản x64). SSMS 20/21 trở xuống **không** được hỗ trợ |
| Quyền | Không cần quyền Administrator (extension cài theo từng user) |
| Xác thực SQL | Windows Authentication hoặc SQL Server Authentication để có gợi ý theo schema (xem mục 7) |

### 1.2 Cài bằng bộ cài (khuyến nghị)

Tải `SqlSense-<phiên bản>.zip` ở trang
[Releases](https://github.com/dathoang/SqlSense/releases/latest) của GitHub. Trang này cũng có riêng file
`SqlSense-<phiên bản>.vsix` (cài thủ công, mục 1.3) và tài liệu này dạng Word. Bộ cài là thư mục / file zip
`SqlSense-<phiên bản>` gồm:

| File | Dùng để |
|---|---|
| `SqlSense.vsix` | Gói extension |
| `Install.cmd` / `Install.ps1` | Cài hoặc nâng cấp |
| `Uninstall.cmd` / `Uninstall.ps1` | Gỡ cài đặt |
| `SsmsSetup.ps1` | Hàm dùng chung cho hai script trên |
| `HUONG-DAN-SU-DUNG.docx` | Tài liệu này (Word) |
| `LICENSE` | Giấy phép MIT |

Các bước:

1. Giải nén `SqlSense-<phiên bản>.zip` ra một thư mục bất kỳ.
   Nếu Windows chặn file tải về: chuột phải file zip › **Properties** › tick **Unblock** trước khi giải nén.
2. **Đóng hết SSMS.**
3. Nhấp đúp **`Install.cmd`**. Script tự tìm mọi bản SSMS 22 trên máy và cài vào đó.
   Kết thúc thành công sẽ thấy dòng màu xanh `Đã cài SqlSense x.y.z.`
4. Mở SSMS 22 — menu **Tools › SqlSense** xuất hiện là đã cài xong.

Chạy từ PowerShell (tuỳ chọn nâng cao):

```powershell
.\Install.ps1                    # cài vào mọi SSMS 22
.\Install.ps1 -CloseSsms         # tự đóng SSMS đang mở (mất nội dung chưa lưu!)
.\Install.ps1 -InstanceId 04cbd0c1   # chỉ cài vào một instance (InstallationID trong SSMS.isolation.ini)
```

> **Không nhấp đúp trực tiếp file `.vsix`** nếu máy có cài Visual Studio: Windows có thể mở nó bằng VSIX
> Installer của Visual Studio và cài nhầm chỗ. Luôn dùng `Install.cmd`.

### 1.3 Cài thủ công (khi không chạy được script)

```powershell
& "C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\VSIXInstaller.exe" /instanceIds:<InstanceId> "SqlSense.vsix"
```

`<InstanceId>` là giá trị `InstallationID=` trong
`C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\SSMS.isolation.ini`.

### 1.4 Thiết lập lần đầu

1. **Tắt IntelliSense có sẵn của SSMS** để không bị hai danh sách gợi ý cùng lúc. Mặc định SqlSense tự tắt
   (Tools › Options › SqlSense › General › *Turn off SSMS IntelliSense while SqlSense is enabled*). Nếu vẫn thấy hai
   danh sách, tắt tay ở Tools › Options › Text Editor › Transact-SQL › IntelliSense, rồi mở lại cửa sổ query.
2. Mở một cửa sổ query đã kết nối database, vào **Tools › SqlSense › Show Log** và kiểm tra có dòng
   `SqlSense … loaded` và dòng nạp schema của database.
3. (Tuỳ chọn) Nếu team đang dùng style của SQL Prompt: **Tools › SqlSense › Import SQL Prompt Style...** và chọn
   file `.json` của style đó (xem mục 3.3).

### 1.5 Nâng cấp

Chạy `Install.cmd` của bản mới. Nếu báo *"Phiên bản x.y.z đã được cài rồi"* tức bản trong gói trùng bản đang cài:
chạy `Uninstall.cmd` rồi `Install.cmd`, hoặc xin bản build có số phiên bản cao hơn.

### 1.6 Gỡ cài đặt

Đóng SSMS rồi nhấp đúp **`Uninstall.cmd`**, hoặc trong SSMS: **Extensions › Manage Extensions** › SqlSense ›
Uninstall. Thiết lập, snippet riêng và file màu kết nối (`Documents\SqlSense`) được giữ lại.

---

## 2. Gợi ý và tự hoàn thành (use case chính)

Danh sách gợi ý tự mở khi gõ; **Ctrl+Space** mở bất cứ lúc nào. **Tab/Enter** chọn, **Esc** đóng.
Tìm kiếm mờ: gõ `soh` tìm được `SalesOrderHeader`; khớp đầu từ được xếp trước.

### 2.1 Viết SELECT nhanh

```sql
ssf⇥                     →  SELECT * FROM |
SELECT * FROM cus⇥       →  SELECT * FROM dbo.Customers
SELECT * FROM dbo.Customers AS ⇥  →  gợi ý alias c
```

* Sau `FROM` / `JOIN` / `APPLY` / `UPDATE` / `INSERT INTO`: gợi ý bảng, view, hàm bảng.
* Chọn bảng sẽ tự thêm schema; mặc định **không** thêm alias. Gõ `AS` sau tên bảng thì danh sách tự mở với alias gợi ý,
  không trùng alias đã có (`Customers` → `c`, `SalesOrderHeader` → `soh`; bảng thứ hai cùng tên → `c2`).
* Muốn chọn bảng là có alias luôn: bật Tools › Options › SqlSense › Suggestions › *Add table aliases*
  (`dbo.Customers c`); bật thêm *Add AS before table aliases* để được `dbo.Customers AS c`.
* Trong danh sách cột / WHERE / ORDER BY: gợi ý cột của các bảng trong câu, hàm, biến, từ khoá.
* Đối số đầu của `DATEDIFF` / `DATEADD` / `DATEDIFF_BIG` / `DATETRUNC` / `DATE_BUCKET` / `DATEPART` / `DATENAME`:
  gợi ý đơn vị ngày giờ (`DATEDIFF(day` → `DAY`, không phải hàm `DAY()`); `DATEPART` / `DATENAME` có thêm `WEEKDAY`,
  `ISO_WEEK`, `TZOFFSET`.
* Các chỗ khác mà T-SQL cần từ khoá hoặc giá trị cố định chứ không phải biểu thức:

```sql
CONVERT(⇥                                  -- kiểu dữ liệu (cả TRY_CONVERT)
CONVERT(varchar(10), OrderDate, ⇥          -- style: 103 dd/mm/yyyy, 112 yyyymmdd, 120 yyyy-mm-dd hh:mi:ss …
FROM dbo.Customers c WITH (⇥               -- table hint: NOLOCK, READPAST, UPDLOCK, ROWLOCK, INDEX() …
… OPTION (⇥                                -- query hint: RECOMPILE, OPTIMIZE FOR UNKNOWN, MAXDOP 1 …
ROW_NUMBER() OVER (⇥                       -- PARTITION BY, ORDER BY
… OVER (PARTITION BY a ORDER BY b ⇥        -- DESC, ASC, ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW …
SET ⇥                                      -- NOCOUNT ON, XACT_ABORT ON, STATISTICS IO, TIME ON … và các biến
SET TRANSACTION ISOLATION LEVEL ⇥          -- READ COMMITTED, READ UNCOMMITTED, SNAPSHOT …
SET IDENTITY_INSERT ⇥                      -- bảng, sau đó ON / OFF
COUNT(⇥                                    -- DISTINCT đứng đầu (cả SUM, AVG, MIN, MAX …)
```

* Gõ `c.` → chỉ cột của bảng có alias `c`; `dbo.` → các object trong schema; `TenDb.` → các schema.
* Gõ trọn một tên (ví dụ `sys`) thì tên đó được chọn trước các bảng bắt đầu bằng nó. Dấu `.` chỉ chèn schema, database,
  alias hoặc đúng tên vừa gõ, không bao giờ chèn một bảng kèm alias: `FROM sys.` giữ nguyên `sys.` rồi liệt kê view hệ thống.
* Nhận biết CTE, bảng tạm `#t` (`CREATE TABLE #t`, `SELECT … INTO #t`), biến bảng, derived table.
* Cột được gợi ý theo đúng cấp truy vấn: trong `SELECT … FROM ph81 WHERE stt_rec NOT IN (SELECT stt_rec FROM ct70)`,
  SELECT ngoài chỉ có cột của `ph81`; trong subquery có cột của `ct70` và của bảng ở truy vấn ngoài. Bảng dẫn xuất
  (`JOIN (SELECT … FROM ct70) AS ct`) và thân CTE chỉ thấy bảng của chính nó, trừ khi dùng `APPLY`. Mỗi nhánh của `UNION` / `EXCEPT` / `INTERSECT`
  chỉ thấy bảng của nhánh đó.

**Tên đầy đủ sang database khác và linked server:**

```sql
SELECT * FROM ⇥                       -- sau bảng/view là các database và linked server
SELECT * FROM Archive.⇥               -- schema của database Archive
SELECT * FROM Archive.hist.⇥          -- bảng/view trong Archive.hist (Archive.. = schema mặc định dbo)
SELECT * FROM REMOTE.⇥                -- database trên linked server REMOTE
SELECT * FROM REMOTE.Sales2.dbo.⇥     -- bảng/view của REMOTE.Sales2.dbo
EXEC Archive.dbo.⇥                    -- procedure của database khác
```

* Alias của các bảng này (`FROM Archive.hist.OldOrders AS o` rồi `o.`) cũng gợi ý cột; rê chuột lên từng phần
  (server, database, schema, bảng, cột) đều có tooltip.
* Lần đầu nhắc tới một database/linked server, metadata của nó được tải ở background; danh sách tự mở lại khi tải xong.
* Cần quyền truy cập database đó; linked server phải là SQL Server và cho phép truy vấn dữ liệu (data access).

### 2.2 JOIN theo khoá ngoại và cột cùng tên

```sql
SELECT *
FROM dbo.SalesOrderHeader AS soh
    JOIN ⇥                       →  bảng có khoá ngoại tới soh xếp đầu (dbo.Customers …)
    JOIN cus⇥ AS ⇥               →  JOIN dbo.Customers AS c
    ON ⇥                         →  ON soh.CustomerID = c.CustomerID
```

Sau `JOIN … ON` SqlSense đề xuất điều kiện lấy từ foreign key giữa các bảng, xếp đầu danh sách.

Tiếp theo là điều kiện theo **cột cùng tên** ở hai bảng, kể cả khi không có foreign key:

* Cột có dạng khoá (tên kết thúc bằng `ID`, `Code`, `Key`, `No`, `Num`, `Number`) đứng trước; nếu có từ hai cột như vậy
  thì có thêm một gợi ý ghép bằng `AND` (ví dụ `b.CustomerID = a.CustomerID AND b.RegionCode = a.RegionCode`).
* Dùng được cả với CTE, bảng tạm, biến bảng, derived table và khi chưa tải được metadata.
* Bỏ qua cột khác kiểu dữ liệu, và cột identity ở cả hai bảng (hai khoá tự tăng không liên quan).
* Tắt ở Tools › Options › SqlSense › Suggestions › *Suggest JOIN on same-named columns*.

**Sắp xếp theo ngữ cảnh:**

* Sau `JOIN`: bảng có foreign key tới một bảng đã có trong câu đứng đầu, mô tả ghi rõ `related to c (FK_…)`.
* Gõ chữ sau `ON` (ví dụ `ON cus`) vẫn lọc được điều kiện JOIN theo tên cột hoặc alias trong điều kiện.
* `ON c.⇥`: điều kiện JOIN viết từ phía `c` (`c.CustomerID = soh.CustomerID`) đứng đầu, chọn là chèn phần còn lại.
* Ngay sau `ON`: cột dạng khoá (`…ID`, khoá chính, khoá ngoại) của bảng vừa JOIN, rồi của các bảng khác, đứng trước các cột còn lại.
* Vế phải của phép so sánh (`ON soh.CustomerID = c.⇥`, `WHERE c.CustomerID = ⇥`): cột tương ứng (cùng tên hoặc đầu kia của
  foreign key) đứng đầu, mô tả ghi `matches soh.CustomerID`. Biến cùng tên (`@CustomerID`) đứng trên cả cột đó; sau đó là
  biến và cột **cùng nhóm kiểu dữ liệu** (số với số, chuỗi với chuỗi, ngày với ngày), rồi mới đến phần còn lại.
* Mục vừa chọn gần đây (bảng, cột, hàm…) được đẩy lên trước các mục khớp ngang nhau. Lịch sử chỉ giữ trong phiên SSMS
  hiện tại. Tắt ở Tools › Options › SqlSense › Suggestions › *Rank recently used suggestions first*.

### Dùng lại cột của SELECT trong WHERE / GROUP BY / HAVING / ORDER BY

```sql
SELECT o.Product, price * quantity AS amount, SUM(price) AS total
FROM sales.OrderLines AS o
WHERE ⇥                 →  gợi ý amount; chọn là chèn  price * quantity
GROUP BY ⇥              →  (select columns)  chèn  o.Product, price * quantity
HAVING ⇥                →  total  chèn  SUM(price)
ORDER BY ⇥              →  amount, total (giữ nguyên alias vì ORDER BY dùng được alias)
```

* SQL Server không cho dùng alias của SELECT trong `WHERE` / `GROUP BY` / `HAVING`, nên SqlSense gợi ý tên alias nhưng chèn
  công thức gốc. Danh sách tự mở ngay sau `WHERE `, `GROUP BY `, `ORDER BY `, `HAVING `.
* `WHERE` bỏ qua cột tổng hợp (`SUM`, `COUNT`…); `HAVING` có cả cột tổng hợp; hàm cửa sổ (`… OVER (…)`) không tính là tổng hợp.
* `GROUP BY`: mục *(select columns)* chèn một lần mọi cột không tổng hợp của SELECT; các cột đã có trong `GROUP BY` thì không
  gợi ý lại.
* Chèn sau một phép tính (`2 * ⇥`) thì công thức có toán tử được bọc ngoặc: `2 * (price + 1)`.
* Dùng được cả trong subquery (lấy SELECT của chính subquery đó) và khi chưa tải được metadata.

### 2.3 Mở rộng `SELECT *` thành danh sách cột

* Gõ `*` (hoặc `c.*`) rồi nhấn **Tab** ngay sau dấu `*`.
* Hoặc đặt con trỏ trên dòng có `*` và nhấn **Ctrl+B, Ctrl+W** (Tools › SqlSense › Expand Wildcard).

### 2.4 INSERT và EXEC có sẵn khuôn

```sql
INSERT INTO cus⇥
-- →
INSERT INTO dbo.Customers (Name, Email)
VALUES (N'', '')                    -- giá trị mẫu theo kiểu dữ liệu, bỏ qua cột identity/computed

EXEC usp_get⇥
-- →
EXEC dbo.usp_GetOrders @CustomerID = 0, @From = SYSDATETIME()
```

Procedure hệ thống cũng được gợi ý, xếp sau procedure của bạn: `EXEC sp_ren⇥` → `EXEC sys.sp_rename`, `EXEC sys.⇥`,
`EXEC msdb.dbo.sp_start⇥`. SqlSense chỉ chèn tên vì phần lớn tham số của chúng là tùy chọn; phần mô tả của gợi ý và tooltip khi
rê chuột liệt kê các tham số (extended procedure như `sp_executesql` không công bố tham số).

Những thứ khác có sẵn trong SQL Server:

* **Hàm dựng sẵn** trong biểu thức (`SERVERPROPERTY`, `OBJECT_DEFINITION`, `HASHBYTES`, `@@PROCID` …), kèm cú pháp.
* **Hàm trả về bảng** sau `FROM`, `JOIN` và `APPLY`: `STRING_SPLIT`, `OPENJSON`, `GENERATE_SERIES`, `OPENROWSET` …
  Cột của chúng cũng được gợi ý, kể cả cột khai báo trong `OPENJSON(…) WITH (…)`.
* **Bảng và view của msdb**: `SELECT * FROM msdb.dbo.sysjobs⇥`, `backupset`, `sysjobhistory` …
* **Function hệ thống**: `sys.fn_varbintohexstr`, `msdb.dbo.agent_datetime` …

Muốn ẩn procedure, view, bảng và function hệ thống (không gồm hàm dựng sẵn), tắt
Tools › Options › SqlSense › **Include system objects**.

Bảng ở database khác hoặc linked server cũng được: `INSERT INTO DbA.dbo.⇥` chọn bảng là có danh sách cột và
`VALUES`. Danh sách dài (dòng `INSERT INTO … (…)` vượt 80 ký tự) được ngắt dòng giống khi định dạng (xem 3.3):

```sql
INSERT INTO DbA.dbo.CustomerHistory (
    CustomerID, FirstName, LastName, Email, Phone, Address, City, Country,
    CreatedAt, CreatedBy
)
VALUES (
    0, N'', N'', '', '', N'', N'', N'',
    SYSDATETIME(), N''
)
```

Khi con trỏ nằm trên một cột trong danh sách cột của INSERT, giá trị tương ứng trong `VALUES` được tô sáng (và
ngược lại) — tiện kiểm tra INSERT dài. Màu đổi ở Tools › Options › Environment › Fonts and Colors ›
*SqlSense INSERT column/value*.

### 2.5 Sửa procedure / function / view / trigger có sẵn

Gõ `ALTER PROCEDURE ` (hoặc `ALTER PROC`, `ALTER FUNCTION`, `ALTER VIEW`, `ALTER TRIGGER`) — danh sách chỉ hiện các
object **đúng loại** đó trong database. Chọn một object trong cửa sổ query **trống** (hoặc batch trống sau `GO`):

```sql
ALTER PROCEDURE usp_get⇥
-- → sau giây lát, toàn bộ câu lệnh được thay bằng định nghĩa hiện tại của procedure:
-- header comment
ALTER PROCEDURE dbo.usp_GetOrders @CustomerID int, @From date = NULL
AS
SELECT …
```

* Giống *Script as ALTER* của Object Explorer nhưng không cần rời bàn phím: comment đầu và thân giữ nguyên từng ký tự,
  chỉ `CREATE` được đổi thành `ALTER`.
* `CREATE OR ALTER PROCEDURE ` + chọn object → script dạng `CREATE OR ALTER`.
* Định nghĩa được tải ở background nên không làm đứng editor; thanh trạng thái báo *scripting…* / *scripted*.
  Nếu bạn gõ tiếp trước khi tải xong, SqlSense không chèn đè. **Ctrl+Z** quay về chỉ còn tên object.
* Nếu sau tên đã có thân (`AS …`), SqlSense chỉ thay tên, không chèn thêm định nghĩa.
* Object CLR, `WITH ENCRYPTION` hoặc thiếu quyền `VIEW DEFINITION` → chỉ chèn tên, thanh trạng thái báo lý do.
* `DROP PROCEDURE ` / `DROP TRIGGER IF EXISTS ` … cũng gợi ý đúng loại object (chỉ chèn tên).
* `CREATE TRIGGER trg ON ` gợi ý bảng và view.
* Tắt ở Tools › Options › SqlSense › Suggestions › *ALTER scripts the object's definition*.

### 2.6 Phân quyền: user, role, login, schema

Khi viết câu lệnh bảo mật, danh sách gợi ý đúng loại đối tượng đang có trên server/database:

```sql
ALTER ROLE ⇥                              -- role của database (role của bạn đứng trước db_datareader, db_owner …)
ALTER ROLE app_readers ADD MEMBER ⇥       -- user và role của database
ALTER SERVER ROLE sysadmin ADD MEMBER ⇥   -- login và server role
GRANT SELECT ON ⇥                         -- bảng, view, procedure, function, schema (không có trigger)
GRANT SELECT ON dbo.Customers TO ⇥        -- user, role, application role (sau dấu phẩy cũng vậy)
REVOKE EXECUTE ON SCHEMA::sales FROM ⇥
```

* `ALTER` / `DROP [IF EXISTS]` + `ROLE`, `USER`, `LOGIN`, `APPLICATION ROLE`, `SERVER ROLE`, `SCHEMA`, `DATABASE`
  gợi ý đối tượng có sẵn cùng loại; `CREATE ROLE ` / `CREATE USER ` … là tên mới nên không gợi ý.
* `CREATE USER u FOR LOGIN `, `WITH LOGIN = ` → login; `WITH DEFAULT_SCHEMA = ` → schema;
  `WITH DEFAULT_DATABASE = ` → database; `CREATE SCHEMA s AUTHORIZATION ` và `ALTER AUTHORIZATION ON … TO ` → user/role.
* `ON SCHEMA::`, `ROLE::`, `USER::`, `LOGIN::`, `DATABASE::`, `OBJECT::` gợi ý theo đúng loại sau `::`.
* Quyền cấp server (`GRANT VIEW SERVER STATE TO `, `ALTER ANY LOGIN`, `ON LOGIN::` …) gợi ý login và server role.
* Mô tả bên cạnh mỗi mục cho biết loại (`SQL_USER`, `WINDOWS_GROUP` …), thành viên của role, role mà user thuộc về.
  Tên có ký tự đặc biệt (`CORP\alice`) được chèn trong `[ ]`.
* Danh sách login và server role chỉ có khi tài khoản đang kết nối được xem chúng (quyền mặc định thấy chính mình và
  các server role); thiếu quyền thì phần đó trống, các gợi ý khác vẫn chạy.

### 2.7 Xem thông tin khi rê chuột

Để chuột lên một tên trong script, một tooltip cho biết đó là gì:

| Rê chuột lên | Tooltip hiện |
|---|---|
| Bảng, view, alias (`c` trong `c.Name`) | Tên đầy đủ, các cột với kiểu dữ liệu, null/not null, identity; khoá ngoại của bảng |
| Cột (`Name`, `c.Name`, `dbo.Customers.Name`) | Bảng chứa cột, kiểu dữ liệu, null/not null |
| Procedure, function | Danh sách tham số (kiểu, `OUTPUT`, có giá trị mặc định); cột trả về của table-valued function |
| Trigger | Bảng/view mà trigger gắn vào |
| CTE, bảng tạm `#t`, biến bảng | Danh sách cột |
| Biến `@x` | Kiểu đã khai báo; `@@ROWCOUNT` … và hàm có sẵn (`ISNULL`, `LEFT` …) hiện cú pháp và mô tả |
| Schema | Số bảng/view/procedure… trong schema |
| Database | Trạng thái (nếu không ONLINE), recovery model, compatibility level, các file của database hiện tại, lần backup full/differential/log gần nhất |
| Index (`ALTER INDEX ix ON …`) | Loại index, cột khoá, cột `INCLUDE`, bảng; tooltip của bảng cũng liệt kê các index |
| User, role, login | Loại, login tương ứng, schema/database mặc định, thành viên của role, role mà user thuộc về |

* Không cần kết nối cho biến, CTE, bảng tạm và hàm có sẵn; thông tin object cần metadata đã tải (như gợi ý).
* Tắt ở Tools › Options › SqlSense › General › *Show object info on hover*. Nếu IntelliSense của SSMS đang bật, có thể
  thấy thêm tooltip của SSMS.

### 2.8 Backup, restore và bảo trì

```sql
BACKUP DATABASE ⇥                         -- database trên server
BACKUP DATABASE Shop TO ⇥                 -- DISK = N'Shop_20261023_1405.bak' (tên có ngày giờ), DISK = N'', URL = N''
BACKUP DATABASE Shop TO DISK = N'…' WITH ⇥  -- COMPRESSION, COPY_ONLY, DIFFERENTIAL, CHECKSUM, INIT, STATS = 10 …
RESTORE DATABASE Shop FROM ⇥              -- các file backup gần nhất của Shop (lịch sử trong msdb)
RESTORE DATABASE Shop FROM DISK = N'…' WITH ⇥  -- RECOVERY, NORECOVERY, REPLACE, MOVE N'' TO N'', STATS = 10 …
```

* `BACKUP ` / `RESTORE ` gợi ý `DATABASE`, `LOG`, `FILELISTONLY FROM`, `HEADERONLY FROM`, `VERIFYONLY FROM` …
* `BACKUP LOG Shop TO ` gợi ý file `.trn`. Tên file không có thư mục thì SQL Server ghi vào/đọc từ thư mục backup mặc
  định của server.
* `RESTORE DATABASE ` gợi ý cả database đang `RESTORING` (sau `NORECOVERY`). File backup gần nhất chỉ có khi tài khoản đọc
  được `msdb`; mô tả cho biết loại backup và thời điểm.
* `DBCC ` gợi ý các lệnh (`CHECKDB`, `CHECKTABLE`, `SHRINKFILE`, `SQLPERF(LOGSPACE)`, `FREEPROCCACHE` …);
  `DBCC CHECKDB (` → database; `DBCC CHECKIDENT (` / `CHECKTABLE (` → bảng, chèn dạng chuỗi `'dbo.Customers'`;
  `DBCC SHRINKFILE (` → file của database (`N'Shop_log'`); `… WITH ` → `NO_INFOMSGS`, `PHYSICAL_ONLY` …
* `ALTER DATABASE Shop ` gợi ý `SET …`, `MODIFY FILE`, `ADD FILE`, `MODIFY NAME`; `SET ` gợi ý `RECOVERY SIMPLE`,
  `SINGLE_USER WITH ROLLBACK IMMEDIATE`, `COMPATIBILITY_LEVEL = 160`, `READ_COMMITTED_SNAPSHOT ON`, `QUERY_STORE = ON` …;
  `MODIFY FILE (NAME = ` gợi ý file.
* Index: `ALTER INDEX ` gợi ý `ALL ON` và các index (chọn một index chèn luôn `IX_… ON dbo.Bang`); `DROP INDEX ` cũng vậy;
  `ALTER INDEX … ON dbo.Bang ` → `REBUILD`, `REBUILD WITH (ONLINE = ON)`, `REORGANIZE`, `DISABLE` …;
  `CREATE INDEX ix ON ` → bảng, `(` và `INCLUDE (` → cột của bảng đó.
* `UPDATE STATISTICS ` → bảng, sau tên bảng → `WITH FULLSCAN`, `WITH SAMPLE 25 PERCENT` …
* Snippet: `bakd` (backup full), `bakl` (backup log), `rsdb` (restore), `chkdb` (DBCC CHECKDB) — xem 2.10.

### 2.9 Tạo và sửa bảng

```sql
CREATE TABLE dbo.Orders (
    OrderID int ⇥                      -- sau tên cột: kiểu dữ liệu (int, nvarchar, decimal …)
    OrderID int ⇥                      -- sau kiểu: NOT NULL, NULL, IDENTITY(1, 1), PRIMARY KEY, DEFAULT, REFERENCES …
    CustomerID int REFERENCES ⇥        -- bảng; REFERENCES dbo.Customers ( → cột của bảng đó
    ⇥                                   -- đầu dòng: CONSTRAINT, PRIMARY KEY (), UNIQUE (), FOREIGN KEY () REFERENCES, CHECK ()
    CONSTRAINT PK_Orders ⇥             -- PRIMARY KEY CLUSTERED (), UNIQUE (), FOREIGN KEY () REFERENCES …
    CONSTRAINT PK_Orders PRIMARY KEY (⇥ -- các cột đã khai báo ở trên
)
ALTER TABLE dbo.Customers ⇥            -- ADD, ALTER COLUMN, DROP COLUMN, DROP CONSTRAINT, NOCHECK CONSTRAINT, ENABLE TRIGGER …
ALTER TABLE dbo.Customers ALTER COLUMN ⇥     -- cột của bảng; sau tên cột → kiểu; sau kiểu → NULL / NOT NULL
ALTER TABLE dbo.Customers DROP CONSTRAINT ⇥  -- khoá chính, unique, khoá ngoại của bảng
```

* Áp dụng cho `CREATE TABLE`, `DECLARE @t TABLE (…)`, `CREATE TYPE … AS TABLE (…)`, `RETURNS @t TABLE (…)` và
  `ALTER TABLE … ADD`.
* Khoá ngoại: `… REFERENCES dbo.Bang (Cot) ` gợi ý `ON DELETE CASCADE`, `ON DELETE SET NULL`, `ON UPDATE CASCADE` …;
  `ON ` → `DELETE` / `UPDATE`; `ON DELETE ` → `CASCADE`, `NO ACTION`, `SET NULL`, `SET DEFAULT`.
* `ALTER TABLE … ADD CONSTRAINT DF_x DEFAULT 0 ` gợi ý `FOR`, rồi cột của bảng.
* `NOCHECK CONSTRAINT ` / `CHECK CONSTRAINT ` gợi ý `ALL` và khoá ngoại; `ENABLE TRIGGER ` / `DISABLE TRIGGER ` gợi ý `ALL`
  và trigger của bảng. Ràng buộc CHECK và DEFAULT có sẵn chưa nằm trong danh sách gợi ý.
* Trong ngoặc của kiểu (`decimal(18, `), `IDENTITY(` và sau `CONSTRAINT ` (tên mới) không hiện gợi ý.

### 2.10 Snippet

Gõ phím tắt rồi nhấn **Tab**:

| Phím tắt | Sinh ra | Phím tắt | Sinh ra |
|---|---|---|---|
| `ssf` | `SELECT * FROM` | `bt` | Transaction + TRY/CATCH + ROLLBACK |
| `st100` | `SELECT TOP 100 * FROM` | `tc` | `BEGIN TRY … END CATCH` |
| `scf` | `SELECT COUNT(*) FROM` | `ifex` | `IF EXISTS (SELECT 1 FROM …)` |
| `sdf` | `SELECT DISTINCT … FROM` | `cte` | `WITH cte AS (…)` |
| `ii` / `iis` | `INSERT INTO` / `INSERT … SELECT` | `cur` | Vòng lặp cursor |
| `uu` | `UPDATE … SET` | `cp` / `cv` | `CREATE OR ALTER PROCEDURE / VIEW` |
| `df` | `DELETE FROM` | `ct` / `tt` | `CREATE TABLE` / bảng tạm `#` |
| `ij` / `lj` | `INNER / LEFT JOIN … ON` | `dt` | `DROP TABLE IF EXISTS` |
| `w2` | `WHERE … = ` | `sn` | `SET NOCOUNT ON;` |
| `ob` / `gb` | `ORDER BY` / `GROUP BY` | `rn` | `ROW_NUMBER() OVER (…)` |
| `be` | `BEGIN … END` | `sp_who` | Các session đang chạy, đang block |
| `bakd` / `bakl` | `BACKUP DATABASE / LOG … WITH COMPRESSION` | `rsdb` | `RESTORE DATABASE … WITH REPLACE` |
| `chkdb` | `DBCC CHECKDB (…) WITH NO_INFOMSGS` | | |

**Snippet riêng của bạn / của team:** tạo file `<phím tắt>.sql` trong `Documents\SqlSense\Snippets`
(hoặc thư mục đặt ở Tools › Options › SqlSense › General › *Snippets folder* — có thể trỏ tới thư mục dùng chung).
Dòng đầu `-- mô tả` là mô tả hiển thị; `$CURSOR$` đánh dấu vị trí con trỏ sau khi chèn. Ví dụ `audit.sql`:

```sql
-- Lịch sử thay đổi của một bản ghi
SELECT *
FROM dbo.AuditLog
WHERE TableName = N'$CURSOR$'
ORDER BY ChangedAt DESC;
```

### 2.11 Khác

* Gõ `(`, `[`, `'` tự thêm dấu đóng; gõ dấu đóng sẽ đè lên dấu có sẵn.
* Chọn gợi ý khi con trỏ đang ở giữa một từ chỉ chèn tại con trỏ (thay phần đã gõ), phần chữ phía sau con trỏ được giữ nguyên.
* `DECLARE @x ` / `CAST(… AS ` gợi ý kiểu dữ liệu; `USE ` gợi ý database; `@` gợi ý biến đã khai báo.
* `USE TenDb` trong script đổi database dùng cho gợi ý ở các câu bên dưới. Metadata của mỗi database được cache riêng
  (mặc định 30 phút), nên quay lại database đã dùng thì có gợi ý ngay. Database chưa tải lần nào: danh sách tên database,
  linked server, login vẫn hiện ngay (lấy từ database đã cache trên cùng server); bảng, cột hiện khi tải xong.

---

## 3. Định dạng SQL

### 3.1 Dùng

* **Ctrl+K, Ctrl+Y** — định dạng vùng chọn, hoặc cả tài liệu nếu không chọn gì.
* Hoặc Tools › SqlSense › Format SQL; Edit › Advanced › Format Document / Format Selection.

```sql
select c.CustomerID, c.Name, count(*) as n from dbo.Customers c inner join sales.Orders o on o.CustomerID = c.CustomerID and o.Total > 0 where c.Active = 1 group by c.CustomerID, c.Name order by n desc
```

thành (style mặc định)

```sql
SELECT c.CustomerID,
       c.Name,
       COUNT(*) AS n
FROM dbo.Customers c
    INNER JOIN sales.Orders o
        ON o.CustomerID = c.CustomerID
           AND o.Total > 0
WHERE c.Active = 1
GROUP BY c.CustomerID,
         c.Name
ORDER BY n DESC
```

### 3.2 An toàn

Sau khi định dạng, SqlSense so sánh lại toàn bộ token với bản gốc. Nếu có bất kỳ thay đổi nào ngoài khoảng trắng
và chữ hoa/thường của từ khoá, **không có gì bị thay đổi** và lý do hiện ở thanh trạng thái. Comment và dòng trống
giữa các câu lệnh được giữ nguyên. Luôn có thể **Ctrl+Z** để hoàn tác.

### 3.3 Tuỳ chỉnh style

Tools › Options › **SqlSense › Formatting**: kích thước thụt lề, chữ hoa/thường cho keyword / hàm / kiểu dữ liệu /
`@@ROWCOUNT`, dấu phẩy đầu dòng, mỗi cột một dòng, xuống dòng trước `AND`/`OR`, thụt JOIN, vị trí `WHEN` đầu tiên,
kiểu ngoặc của subquery và `CREATE TABLE` / `INSERT`, căn alias / comment, giữ câu ngắn trên một dòng (*Collapse short code*), …

**Danh sách cột của INSERT:** khi dòng `INSERT INTO bảng (cột, …)` dài hơn 80 ký tự (tuỳ chọn *Wrap INSERT column
lists longer than*; 0 = không bao giờ ngắt, 1 = mỗi cột một dòng), các cột được xếp kín từng dòng tới độ rộng đó.
`VALUES` một dòng giá trị hoặc danh sách `SELECT` của `INSERT … SELECT` ngắt sau đúng các cột ấy, nên dòng thứ n của
giá trị khớp dòng thứ n của cột. `VALUES` nhiều dòng giữ mỗi dòng giá trị trên một dòng. Kiểu ngoặc theo
*CREATE TABLE / INSERT parentheses*, dấu phẩy đầu hay cuối dòng theo *Leading commas*:

```sql
INSERT INTO tblA (
    col1, col2, col3, col4, col5
  , col21, col22, col23, col24, col25
)
SELECT col1, col2, col3, col4, col5
     , col21, col22, col23, col24, col25
FROM tblB
```

**Danh sách giá trị của IN:** khi `IN ( … )` làm dòng dài quá 80 ký tự (tuỳ chọn *Wrap IN lists past column*;
0 = không bao giờ ngắt), các giá trị được xếp kín từng dòng tới độ rộng đó, dòng tiếp theo thẳng hàng sau dấu `(`:

```sql
WHERE so_ct IN ('K000226079', 'K000226079', 'K000226079', 'K000226079',
                'K000226079', 'K000226079')
```

**Thống nhất style cho cả team:** export style từ SQL Prompt (file `.json`) rồi mỗi người chạy
**Tools › SqlSense › Import SQL Prompt Style...**. Hộp thoại sau khi import liệt kê số thiết lập đã áp dụng và
những thiết lập chưa có tương đương; chi tiết ở Show Log.

---

## 4. Đóng mở code (folding)

Script dài có thể gập lại theo khối, giống VS Code. Bên trái số dòng có **mũi tên** (chevron) ở đầu mỗi vùng gập
được; bấm vào để gập/mở. Rê chuột lên phần đã gập để xem nội dung bên trong.

Vùng gập được:

| Vùng | Ví dụ |
|---|---|
| Khối `BEGIN … END`, `BEGIN TRY … END TRY`, `BEGIN CATCH … END CATCH` | thân `IF`, `WHILE`, procedure |
| `CASE … END` nhiều dòng | |
| Câu lệnh nhiều dòng | `SELECT`, `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `WITH` (CTE), `EXEC`, `DECLARE`, `CREATE`/`ALTER` |
| Cả procedure / function / view / trigger | từ `CREATE`/`ALTER` tới hết batch (trước `GO`) |
| Ngoặc `( … )` nhiều dòng | subquery, danh sách cột của `CREATE TABLE`, `VALUES` |
| Comment | `/* … */` nhiều dòng; nhiều dòng `--` liền nhau |
| Vùng tự đặt tên | từ `-- #region Tên` tới `-- #endregion` |

```sql
-- #region Chuẩn bị dữ liệu
DECLARE @from date = '2024-01-01',
        @to   date = '2024-12-31';
-- #endregion

IF @from < @to
BEGIN
    SELECT c.CustomerID,
           c.Name
    FROM dbo.Customers c
    WHERE c.CreatedAt BETWEEN @from AND @to;
END
```

**Cấp (level):** vùng không nằm trong vùng nào khác là cấp 1, vùng nằm ngay trong nó là cấp 2, … Ở ví dụ trên, `#region`
và khối `BEGIN … END` là cấp 1; `DECLARE` và `SELECT` là cấp 2.

Phím tắt (bấm **Ctrl+K**, thả ra, rồi bấm phím thứ hai), cũng có ở **Tools › SqlSense › Folding**:

| Phím | Lệnh |
|---|---|
| Ctrl+K, Ctrl+1 … Ctrl+7 | **Fold Level N**: gập mọi vùng cấp N (trừ vùng đang chứa con trỏ) |
| Ctrl+K, Ctrl+0 | **Fold All**: gập tất cả |
| Ctrl+K, Ctrl+J | **Unfold All**: mở tất cả |
| Ctrl+K, Ctrl+[ | **Fold Recursively**: gập vùng tại con trỏ và mọi vùng bên trong |
| Ctrl+K, Ctrl+] | **Unfold Recursively**: mở vùng tại con trỏ và mọi vùng bên trong |
| Ctrl+K, Ctrl+8 | **Fold All #region Blocks**: gập mọi vùng `-- #region` |
| (chỉ có trong menu) | **Fold All Comments**: gập mọi comment |
| Ctrl+M, Ctrl+M | Gập/mở vùng tại con trỏ (lệnh có sẵn của SSMS) |

Mẹo: muốn xem "dàn ý" một script dài, bấm **Ctrl+K, Ctrl+1** — mỗi câu lệnh, khối và region ngoài cùng thu về một dòng.

Tuỳ chọn ở Tools › Options › **SqlSense › General**: *Code folding* (bật/tắt cả tính năng) và *Fold statements*
(tắt nếu chỉ muốn gập khối, ngoặc, comment và region, không gập từng câu lệnh).

---

## 5. Làm việc với kết quả truy vấn

Chuột phải trên lưới kết quả (Results grid):

| Lệnh | Tác dụng |
|---|---|
| **Open Results in Excel** | Lưu lưới kết quả thành file `.xlsx` (giữ kiểu số/ngày) và mở bằng Excel. Tối đa 1.048.575 dòng (giới hạn Excel); nếu máy không có ứng dụng mở `.xlsx`, đường dẫn file hiện ở thanh trạng thái |
| **Script Results as INSERT** | Sinh các câu `INSERT … VALUES` từ kết quả, mở trong cửa sổ query mới (không mở được thì copy vào clipboard). Tên bảng đích được đoán từ câu SELECT đã chạy |

Nếu chọn nhiều ô trước khi bấm, chỉ các ô đã chọn được xuất. Dùng để: chuyển dữ liệu mẫu giữa môi trường,
tạo script seed/test data, gửi số liệu cho người không dùng SSMS.

---

## 6. Tô màu cửa sổ theo kết nối (tránh chạy nhầm PROD)

Mỗi cửa sổ query được tô màu tab, khung editor và thanh trạng thái theo server/database đang kết nối.

### 6.1 Đặt màu nhanh từ tab

Chuột phải lên **tab** cửa sổ query › **Connection Color**:

* **Db ›** chọn màu — áp dụng cho đúng *server/database* này.
* **Server ›** chọn màu — áp dụng cho mọi database trên server này.
* **No Color** — không tô (ví dụ loại `tempdb` khỏi màu của server), **Custom...** — chọn màu tuỳ ý,
  **Remove Rule** — xoá quy tắc.

### 6.2 File quy tắc

**Tools › SqlSense › Edit Connection Colors...** mở `Documents\SqlSense\ConnectionColors.txt`. Lưu file là áp dụng ngay:

```text
# server[/database] = màu
PROD-SQL01            = Red
PROD-SQL01/Reporting  = Orange
PROD-SQL01/tempdb     = none
*.test.contoso.com    = Green
localhost\*/*_Staging = #8E44AD
```

* `*` và `?` là ký tự đại diện, không phân biệt hoa/thường.
* Quy tắc có database thắng quy tắc chỉ có server; còn lại dòng khớp đầu tiên thắng.
* Màu: `#RRGGBB`, `#AARRGGBB`, tên (Red, DarkRed, Orange, Yellow, Gold, Green, DarkGreen, Teal, Cyan, Blue, Navy,
  Purple, Magenta, Pink, Brown, Gray, Black, White) hoặc `none`.
* Cửa sổ không khớp quy tắc nào dùng màu chọn trong hộp thoại Connect của SSMS (Options › *Use custom color*).
* Có thể đặt file ở thư mục dùng chung để cả team cùng một bộ màu: Tools › Options › SqlSense ›
  Connection Colors › *Connection colours file*.

Menu *Set Tab Color* có sẵn của SSMS được ẩn đi vì nó lưu màu theo file và sẽ xung đột (bật lại ở Options nếu cần).

---

## 7. Thiết lập và xử lý sự cố

### 7.1 Menu Tools › SqlSense

| Lệnh | Khi nào dùng |
|---|---|
| Format SQL (Ctrl+K, Ctrl+Y) | Định dạng |
| Expand Wildcard (Ctrl+B, Ctrl+W) | Mở rộng `SELECT *` |
| Folding › … | Gập/mở code theo cấp (mục 4) |
| **Refresh Suggestions** (Ctrl+Shift+D) | Tải lại ngay metadata của database đang dùng ở cửa sổ query (hoặc database của `USE` phía trên con trỏ). Gợi ý vẫn dùng bản cũ cho tới khi bản mới xong |
| Refresh All Suggestions | Đánh dấu mọi database/linked server đã cache để tải lại ở lần dùng tiếp theo (ví dụ sau khi người khác sửa schema trên nhiều database) |
| Disable / Enable SqlSense | Tạm tắt toàn bộ SqlSense |
| **Show Log** | Xem chẩn đoán (Output pane "SqlSense") |
| Import SQL Prompt Style... | Nhập style định dạng |
| Edit Connection Colors... | Sửa quy tắc màu |

Toàn bộ tuỳ chọn: **Tools › Options › SqlSense** (General, Suggestions, Formatting, Connection Colors).

**Tự làm mới sau DDL:** khi bạn chạy (F5 / Execute) một script có `CREATE`, `ALTER`, `DROP` (bảng, view, procedure,
function, trigger, index, schema, user, role …), `SELECT … INTO` một bảng thật hoặc `sp_rename`, SqlSense tải lại metadata
của các database bị ảnh hưởng khoảng 1–2 giây sau đó. Chỉ xét phần được bôi đen nếu có; theo cả `USE` và tên ba phần
(`Archive.dbo.T`). Bảng tạm `#t`, biến bảng không tính. DDL chạy lâu (ví dụ tạo index trên bảng lớn) thì lần đọc
metadata chờ tới khi DDL xong. DDL qua SQL động (`EXEC('…')`) hoặc từ công cụ khác thì dùng Ctrl+Shift+D.
Tắt ở Tools › Options › SqlSense › General › *Refresh metadata after running CREATE/ALTER/DROP*.

**Trạng thái tải metadata:** mỗi lần SqlSense đọc danh sách object (lần đầu dùng một kết nối/database, khi nhắc tới
database khác hoặc linked server, sau Refresh Suggestions), thanh trạng thái dưới cùng của SSMS hiện biểu tượng động và
dòng *SqlSense: loading metadata for SERVER/Db…*, kể cả khi refresh (thủ công hoặc sau DDL). Xong thì hiện *metadata ready for SERVER/Db: 1.234 objects in 0,8 s*;
lỗi thì hiện lý do (chi tiết trong Show Log). Lần làm mới định kỳ (sau thời gian cache) chạy ngầm, không thông báo.
Tắt ở Tools › Options › SqlSense › General › *Show metadata loading in the status bar*.

### 7.2 Sự cố thường gặp

| Hiện tượng | Nguyên nhân / cách xử lý |
|---|---|
| Không có menu Tools › SqlSense | Cài vào sai instance hoặc SSMS mở khi đang cài. Đóng SSMS, chạy lại `Install.cmd`; kiểm tra Extensions › Manage Extensions |
| Hai danh sách gợi ý cùng hiện | Tắt IntelliSense của SSMS (mục 1.4) rồi mở lại cửa sổ query |
| Chỉ gợi ý từ khoá/hàm, không có bảng/cột | Đăng nhập bằng **Microsoft Entra ID** (chưa hỗ trợ — dùng Windows/SQL auth), SSMS không cung cấp mật khẩu SQL login (tick *Remember password*), hoặc schema đang nạp lần đầu (database lớn mất vài giây — thanh trạng thái hiện *loading metadata…*). Xem Show Log |
| Thiếu bảng/cột vừa tạo | Nếu tạo bằng script trong SSMS thì thường tự cập nhật sau vài giây; nếu không (SQL động, công cụ khác, người khác sửa) bấm **Ctrl+Shift+D** (Refresh Suggestions) |
| Đổi database ở dropdown nhưng gợi ý vẫn của database cũ | Thêm `USE TenDb` ở đầu script, hoặc Ctrl+Shift+D |
| Ctrl+Shift+D không làm gì / làm việc khác | Phím tắt bị lệnh khác chiếm: gán lại ở Tools › Options › Environment › Keyboard, lệnh *SqlSense.RefreshSuggestions* (tương tự cho phím gập code: lệnh *SqlSense.FoldLevel1*, *SqlSense.FoldAll*, …) |
| Mũi tên gập code hiện hai lần ở cùng dòng | Có thể SSMS cũng đang tự gập theo câu lệnh. Tắt IntelliSense của SSMS (mục 1.4) rồi mở lại cửa sổ query, hoặc tắt *Fold statements* của SqlSense |
| Format không làm gì | Xem thanh trạng thái: formatter từ chối vì kết quả sẽ thay đổi token (SQL lỗi cú pháp nặng thường gây ra). Gửi đoạn SQL đó cho nhóm phát triển |
| Cài báo lỗi | Xem log VSIXInstaller ở đường dẫn script in ra (`%TEMP%\SqlSense_install_*.log`) |

Khi báo lỗi, gửi kèm nội dung **Show Log**, phiên bản SqlSense (Extensions › Manage Extensions) và phiên bản SSMS
(Help › About).

---

## 8. Dành cho người build bộ cài

Yêu cầu: Visual Studio 2022/2026 với workload **Visual Studio extension development**, .NET SDK và Node.js 22+
(để sinh tài liệu Word từ `deploy\HUONG-DAN-SU-DUNG.md`; lần đầu script tự chạy `npm ci` trong `deploy\tools`).

```powershell
.\deploy\Build-Package.ps1 -Version 1.9.6           # test + rebuild + đóng gói
.\deploy\Build-Package.ps1 -Version 1.9.6 -Install  # ... và cài luôn vào SSMS trên máy này
.\deploy\Build-Package.ps1 -SkipTests               # giữ nguyên phiên bản, bỏ qua unit test
```

Kết quả: `dist\SqlSense-<version>\` và `dist\SqlSense-<version>.zip` (VSIX + script cài/gỡ + tài liệu Word +
LICENSE), cùng `dist\SqlSense-<version>.vsix` và `dist\HUONG-DAN-SU-DUNG-<version>.docx` để đính kèm riêng lên
GitHub Release; `dist\SqlSense.vsix` luôn là bản build mới nhất. **Phải tăng `-Version`** mỗi lần phát hành, nếu không máy đã cài
bản cũ sẽ từ chối cài đè.

---

## 9. Linux, macOS và các trình soạn thảo khác (Zed)

SSMS chỉ chạy trên Windows. Trên Linux và macOS, cùng bộ máy SqlSense chạy dưới dạng language server `sqlsense-ls`
cho các trình soạn thảo hỗ trợ Language Server Protocol; kho mã có sẵn extension cho trình soạn thảo **Zed**.

Những gì dùng được: gợi ý (bảng, cột, điều kiện JOIN, mẫu INSERT và EXEC, snippet, sinh mã ALTER), định dạng với
cùng các tùy chọn, gập mã, thông tin khi rê chuột, tô sáng cặp cột/giá trị của INSERT và bung `SELECT *`. Truy vấn
chạy bằng `sqlsense-ls run` (gán phím F5), kết quả in dạng văn bản trong terminal của trình soạn thảo. Những gì không
có: lưới kết quả cùng chức năng xuất dữ liệu, và màu theo kết nối, vì chúng thuộc về SSMS.

Cài đặt tóm tắt (chi tiết trong `src/SqlSense.Zed/README.md` của kho mã):

1. Build và cài server: `deploy/Build-LanguageServer.sh --install` (cần .NET 10 SDK).
2. Trong Zed cài extension **SQL**, sau đó chọn **Install Dev Extension** và trỏ tới thư mục `src/SqlSense.Zed`.
3. Lưu kết nối bằng lệnh `sqlsense-ls connection add` trong terminal (lệnh sẽ hỏi server, database và tài khoản), hoặc
   đặt tên các kết nối trong phần cài đặt của Zed:

```json
"lsp": {
  "sqlsense": {
    "settings": {
      "sqlSense": {
        "connections": {
          "dev": "Server=localhost,1433;Database=Shop;User Id=sa;Password=${env:SHOP_DEV_PASSWORD};TrustServerCertificate=true"
        },
        "connection": "dev"
      }
    }
  }
}
```

- `${env:NAME}` đọc mật khẩu từ biến môi trường, nên mật khẩu không nằm trong tệp cài đặt.
- Một tệp có thể chọn kết nối khác bằng chú thích ở dòng đầu: `-- sqlsense: prod`.
- Các tùy chọn ở mục 2 đến 4 giữ nguyên tên, đặt dưới `sqlSense` (`suggestions`, `formatting`, `general`).
- Chỉ hỗ trợ đăng nhập SQL (và Kerberos cho xác thực Windows); Microsoft Entra ID chưa được hỗ trợ.

### 9.1 SqlSense Studio (ứng dụng desktop)

SqlSense Studio là một công cụ truy vấn nhỏ, chạy độc lập trên Linux, macOS và Windows, dùng khi không có SSMS: lưu
kết nối, trình soạn thảo T-SQL có gợi ý, định dạng, gập mã và thông tin nhanh của SqlSense, cùng lưới kết quả. Đây là
một chương trình native; không cần cài .NET. Build và cài từ mã nguồn bằng `deploy/Build-App.sh --install`, sau đó mở
**SqlSense Studio** từ menu ứng dụng hoặc chạy `sqlsense-studio`.

- **Connections…** thêm, sửa, kiểm tra và xoá các kết nối đã lưu (dùng chung với `sqlsense-ls`). Hai danh sách trên
  thanh công cụ chọn kết nối và database cho tab truy vấn đang mở.
- Mỗi tab truy vấn giữ kết nối riêng, nên bảng tạm và `USE` vẫn còn hiệu lực giữa các lần chạy.
- Mật khẩu được lưu trong keyring của desktop (KWallet, GNOME Keyring hoặc KeePassXC, qua Secret Service), không nằm
  trong file kết nối. Nếu không có keyring, ứng dụng sẽ báo, và bấm Save lần thứ hai sẽ giữ mật khẩu trong file.

| Phím | Tác dụng |
|---|---|
| F5 hoặc Ctrl+E | Chạy phần đang chọn, hoặc cả script |
| Alt+Break | Huỷ truy vấn đang chạy |
| Ctrl+Space | Gợi ý |
| Ctrl+Shift+F | Định dạng phần đang chọn, hoặc cả script |
| Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+W | Truy vấn mới / mở / lưu / đóng |
| Ctrl+R | Hiện hoặc ẩn kết quả |
| Ctrl+Shift+R | Tải lại gợi ý |
| Ctrl+C trong lưới | Sao chép các dòng đang chọn (dán được vào bảng tính) |

Tuỳ chọn được đọc từ `~/.config/sqlsense/settings.json`: các tên ở mục 2 đến 4 nằm dưới `"sqlSense"`, và
`"app": { "maxRows": 100000 }` cho số dòng giữ lại của mỗi kết quả.
