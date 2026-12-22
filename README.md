# StorageAtlas

**StorageAtlas**는 Windows 내부 드라이브와 외장하드의 저장공간을 안전하게 스캔·분석·정리하고, **SQLite 오프라인 카탈로그**를 통해 외장하드가 연결 해제된 상태에서도 폴더 구조와 파일을 조회할 수 있는 **WPF (.NET 8) 데스크톱 애플리케이션**입니다.

---

## 주요 기능

### 1. 안전한 비동기 드라이브·폴더 스캔
- 연결된 내부/외장 드라이브 목록을 Win32 `GetVolumeInformationW` 기반으로 조회하며, 드라이브 문자 변경에 흔들리지 않도록 **볼륨 시리얼 번호(Volume Serial Number)** 기준으로 디스크를 식별합니다.
- `async/await`, `CancellationToken`, `IProgress<ScanProgress>`를 통해 UI 프리징 없이 대용량 디스크를 스캔하고 실시간 진행률(스캔 파일 수, 누적 용량, 현재 경로, 경과 시간, 스킵 수)을 표시합니다.
- **심볼릭 링크·정션(`FileAttributes.ReparsePoint`)** 내부로 진입하지 않아 무한 루프와 용량 중복 집계를 원천 차단합니다.
- `UnauthorizedAccessException`, `PathTooLongException`, `IOException`(외장하드 강제 분리 등) 발생 시 전체 스캔을 중단하지 않고 **스킵/경고 로그**로 수집하며, 경고 유형별(전체 / 접근 거부 / 심볼릭링크·정션 / 경로 길이·I/O 오류) 필터와 텍스트 검색을 제공합니다.

### 2. SQLite 오프라인 카탈로그
- 스캔 결과를 `%LocalAppData%\StorageAtlas\catalog.db`에 **WAL 모드**와 **트랜잭션 배치 Insert**로 고속 저장합니다 (`Volumes`, `Snapshots`, `FileEntries`, `DeletionLogs`, `FileHashCache`).
- 저장된 볼륨의 현재 연결 여부를 볼륨 시리얼 번호로 대조해 **Online / Offline** 배지로 표시합니다.
- 외장하드가 분리된 **오프라인 상태**에서도 저장된 스냅샷을 불러와 폴더 트리 탐색, 대용량 파일 확인, 파일명·확장자 검색, 확장자·카테고리 통계를 그대로 이용할 수 있습니다.

### 3. 3단계 점진적 해시 중복 파일 탐지 & 속도 최적화
- 불필요한 전체 디스크 읽기를 막기 위해 3단계 필터링으로 중복 파일을 확정하고 **낭비 용량(`(파일 수 - 1) × 파일 크기`)** 내림차순으로 정렬합니다:
  1. **1단계(크기 비교)**: 0바이트 파일 제외, 동일 크기 파일이 2개 이상인 후보 그룹 추출
  2. **2단계(부분 해시)**: 앞 4KB + 뒤 4KB(8KB 이하 파일은 전체) SHA-256 비교
  3. **3단계(전체 해시)**: 부분 해시 일치 후보만 전체 SHA-256 계산 (`1 MB` 버퍼 + `FileOptions.SequentialScan`)
- **속도 최적화**:
  - **보호 경로(시스템 폴더) 기본 제외** 옵션으로 시스템 파일 해싱을 건너뛰고 제외 건수를 요약 표시합니다.
  - **SQLite 해시 캐시(`FileHashCache`)**에 `FullPath`, `SizeBytes`, `LastWriteTimeUtcTicks`를 함께 저장해 재분석 시 수정되지 않은 파일은 디스크 재읽기 없이 즉시 캐시 히트합니다.
- **원본 보호 UX**: 중복 파일 탭에서는 전체 선택 대신 **중복본만 자동 선택(원본 1개 유지)**과 **선택 해제**를 제공하며, 한 그룹의 모든 파일이 선택되면 경고 배너와 확인 모달 경고를 표시합니다.

### 4. 미사용 파일 필터 & 규칙 기반 정리 추천
- **미사용 파일(Stale Files) 탭**: 90일 / 180일 / 365일 / 사용자 지정 기간, 최소 용량(0 B ~ 1 GB), 기준 시각(`LastWriteTimeUtc` 기본 / `LastAccessTimeUtc` 선택)으로 오래 방치된 대용량 파일을 추출합니다.
- **정리 추천(Cleanup Recommendations) 탭**: 보호 경로를 자동 제외한 상태에서 규칙 기반으로 정리 후보를 분석하고 안전도 배지(**안전** / **확인 권장** / **주의**)와 추천 사유를 제공합니다:
  - **임시·캐시·로그** (`안전`): 비브라우저 앱의 `.tmp`, `.temp`, `.bak`, `.old`, `.dmp`, `.log` 및 `\Temp\`, `\Cache\`, `\CrashDumps\` 경로 파일
  - **로그인·브라우저 정보** (`주의`): Chrome, Edge, Firefox, Brave, Naver Whale, Opera, Vivaldi 및 Windows `INetCache`/`WebCache` 등의 웹 브라우저 캐시·쿠키·로그인(`Login Data`, `logins.json`)·세션(`Local Storage`, `Session Storage`, `IndexedDB`) 데이터를 **안전 범위에서 별도 분리**하여 삭제 전 확인 모달 경고를 표시
  - **오래된 설치 파일** (`확인 권장`): 다운로드 폴더 또는 30일 이상 미수정된 10MB 이상 `.exe`, `.msi`, `.msix`, `.iso`
  - **대용량 오래 미사용 파일** (`확인 권장`): 100MB 이상이면서 180일 이상 미수정된 파일
  - **오래된 대용량 압축 파일** (`주의`): 100MB 이상이면서 90일 이상 미수정된 `.zip`, `.7z`, `.rar`

### 5. 확장자·카테고리 통계 시각화 & 전용 별도 창(`ExtensionFilesWindow`)
- 외부 차트 라이브러리 없이 순수 WPF 컨트롤(`ProportionalBarPanel`, 카드 그리드, `DataGrid`)로 8개 카테고리(`영상`, `이미지`, `오디오`, `압축`, `문서`, `실행/바이너리`, `코드/설정`, `기타`)의 용량 비율을 시각화합니다.
- 카테고리 카드를 **단일 클릭**하면 선택 상태가 강조되면서 하단 확장자 표가 필터링되고, 비모달 전용 창(`ExtensionFilesWindow`)이 즉시 열려 해당 카테고리의 실제 파일 목록(용량 상위 200 / 500 / 1,000개, 창 내 파일명/경로 검색)을 보여줍니다.
- 같은 카드를 다시 클릭하거나 **필터 해제**를 누르면 전체 보기로 복귀하며, 특정 확장자 행을 더블클릭하면 해당 확장자 전용 창을 바로 띄울 수 있습니다.

### 6. 일괄 선택, 안전한 휴지통 삭제, 권한 전환 및 탐색기 연동
- **페이지네이션 & 2가지 일괄 선택·삭제 모드**: 대용량 파일, 미사용 파일, 정리 추천, `ExtensionFilesWindow`에서 페이지 단위(`50 / 100 / 200 / 500`개) 탐색과 함께 두 가지 일괄 선택 방식을 제공합니다.
  - **1페이지씩 삭제 (`현재 페이지 선택` + 헤더 체크박스)**: 현재 보고 있는 1페이지 항목만 선택해 확인 후 안전하게 페이지 단위로 정리합니다.
  - **페이지 상관없이 전체 삭제 (`전체 페이지 선택`)**: 현재 적용된 필터·검색 조건 내 모든 페이지 항목을 일괄 선택하며, 선택 배지(`선택: 250개 (3.15 GB) · 전체 3페이지`)와 삭제 확인 모달의 다중 페이지 안내를 거쳐 한 번에 휴지통으로 이동합니다.
  - 필터·검색이 적용된 화면에서는 **현재 필터/검색 조건에 일치하는 항목만** 선택되어 숨겨진 파일이 실수로 체크되지 않습니다.
- **Windows 휴지통 안전 삭제**: Win32 `SHFileOperationW`(`FO_DELETE`, `FOF_ALLOWUNDO`)로만 파일을 이동하며, 실행 전 반드시 **삭제 확인 모달(`DeleteConfirmationDialog`)**을 거쳐 대상 개수·총 용량·제외된 보호 경로를 확인받습니다.
- **삭제 이력 로그(`DeletionLogs`)**: 모든 삭제 시도(휴지통 이동 성공 / 보호 경로 차단 / 접근 오류 등)를 SQLite에 기록하고 삭제 이력 탭에서 조회할 수 있으며, 삭제 성공 항목은 트리·통계·목록에 즉시 반영됩니다.
- **선택적 관리자 권한 재실행 & 탐색기 열기**: 상단 툴바에서 현재 권한 상태(일반 권한 / 관리자 권한)를 표시하고 필요 시 UAC로 관리자 권한 재실행(취소 시 무중단 유지)할 수 있으며, 모든 주요 목록과 폴더 트리에서 우클릭 또는 버튼으로 **Windows 탐색기에서 열기**를 지원합니다.

---

## 안전 설계 원칙

StorageAtlas는 데이터 손실 사고를 방지하기 위해 아래 안전 원칙을 코드와 단위 테스트(`ArchitectureBoundaryTests`, `ProtectedPathPolicyTests`, `StorageCleanupServiceTests`)로 강제합니다.

1. **영구 삭제 API 0건**: `src/` 전체 코드에서 `File.Delete` 및 `Directory.Delete` 직접 호출이 **0건**임을 정적 테스트로 검증합니다. 모든 삭제는 복구 가능한 Windows 휴지통 이동 API(`WindowsRecycleBinDeleter`)만 사용합니다.
2. **보호 경로 절대 차단 (관리자 권한 포함)**: 앱이 관리자 권한으로 실행 중이더라도 `ProtectedPathPolicy`에 해당하는 경로(`C:\Windows`, `Program Files`, `Program Files (x86)`, `$Recycle.Bin`, `System Volume Information`, 드라이브 루트 등)는 정리 추천, 삭제 미리보기, 휴지통 실행 단계에서 중복 차단됩니다.
3. **오프라인 스냅샷 보호**: 분리된 외장하드의 오프라인 스냅샷을 조회 중일 때는 휴지통 삭제와 탐색기 열기가 차단됩니다.
4. **심볼릭 링크·정션 안전 스킵 & 무중단 스캔**: `ReparsePoint` 내부로 진입하지 않으며, 권한/경로/I/O 오류 발생 시 해당 항목만 안전하게 스킵하고 경고 로그에 기록합니다.
5. **표시 항목 기준 일괄 선택**: 유형 필터나 검색어가 적용된 목록에서 전체 선택 시 현재 화면에 보이는 항목만 선택됩니다.

---

## 4-Layer 아키텍처 구조

엄격한 단방향 의존성 경계(`Domain → Application → Infrastructure / Desktop`)를 유지하며, `ArchitectureBoundaryTests`가 어셈블리 참조와 금지 API 사용 여부를 자동 검증합니다.

```text
StorageAtlas.sln
├── src/
│   ├── StorageAtlas.Domain          # 순수 C# 모델, 인터페이스, 보호 경로·카테고리 정책 (외부 NuGet/UI 참조 0건)
│   ├── StorageAtlas.Application     # 스캔·분석·카탈로그·중복탐지·정리추천·휴지통정리 오케스트레이션 (Domain만 참조)
│   ├── StorageAtlas.Infrastructure  # 파일 스캐너, Win32 볼륨/휴지통/권한/탐색기, SHA-256 해시, SQLite 저장소 (UI 참조 금지)
│   └── StorageAtlas.Desktop         # WPF MVVM View/ViewModel/Custom Control (System.IO / SQLite / Process.Start 직접 참조 금지)
└── tests/
    └── StorageAtlas.Tests           # xUnit 단위·통합·아키텍처 경계·정적 안전성 테스트
```

| 프로젝트 | 타깃 프레임워크 | 책임 범위 |
| --- | --- | --- |
| `StorageAtlas.Domain` | `net8.0` | `FileNode`, `VolumeInfo`, `ScanResult`, `DuplicateGroup`, `CleanupRecommendation`, `ProtectedPathPolicy`, `DefaultFileCategoryClassifier`, 도메인 인터페이스 |
| `StorageAtlas.Application` | `net8.0` | `StorageScanService`, `StorageAnalysisService`, `StorageCatalogService`, `DuplicateDetectionService`, `CleanupRecommendationService`, `StorageCleanupService` |
| `StorageAtlas.Infrastructure` | `net8.0-windows` | `FileSystemScanner`, `WindowsDriveInfoProvider`, `SqliteCatalogRepository`, `SqliteDeletionLogRepository`, `SqliteFileHashCacheRepository`, `Sha256FileHashProvider`, `WindowsRecycleBinDeleter`, `WindowsPrivilegeService`, `WindowsExplorerService` |
| `StorageAtlas.Desktop` | `net8.0-windows` | `MainWindow`, `DeleteConfirmationDialog`, `ExtensionFilesWindow`, `MainViewModel`, `ExtensionFilesWindowViewModel`, `ProportionalBarPanel` |
| `StorageAtlas.Tests` | `net8.0-windows` | 스캔/취소/심볼릭링크, SQLite 오프라인 카탈로그·해시 캐시·삭제 이력, 중복 탐지, 미사용/정리추천/확장자 통계, 일괄 선택, 아키텍처 경계 및 정적 안전성 검증 |

---

## 실행 및 테스트 방법

### 다운로드 (권장)
- GitHub [Releases 페이지](https://github.com/20203074/StorageAtlas/releases/latest)에서 **`StorageAtlas.exe`**를 내려받아 별도 설치 없이 바로 실행할 수 있습니다. (Windows 10/11 x64, .NET 런타임 포함 단일 실행 파일)

### 요구 환경 (직접 빌드 시)
- **OS**: Windows 10 / Windows 11 (x64)
- **SDK**: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 이상 (`.NET 8` 타깃, `Desktop` 및 `Tests`는 상위 메이저 런타임 롤포워드 지원)

### 빌드 (Build)
```powershell
dotnet build StorageAtlas.sln --configuration Release
```

### 단위 테스트 실행 (Test)
```powershell
dotnet test StorageAtlas.sln --configuration Debug
```

### 앱 실행 (Run)
```powershell
dotnet run --project src/StorageAtlas.Desktop/StorageAtlas.Desktop.csproj
```

### 단일 실행 파일(`StorageAtlas.exe`) 배포 (Publish)

**.NET 런타임 포함(Self-Contained) 단일 `StorageAtlas.exe` 배포** (대상 PC에 .NET 런타임 미설치 시 권장, 약 70MB):
```powershell
dotnet publish src/StorageAtlas.Desktop/StorageAtlas.Desktop.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o publish/win-x64-standalone
```

**.NET 8 Desktop Runtime 설치 PC용 경량 단일 `StorageAtlas.exe` 배포**:
```powershell
dotnet publish src/StorageAtlas.Desktop/StorageAtlas.Desktop.csproj `
  -c Release `
  -r win-x64 `
  --self-contained false `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o publish/win-x64-fdd
```

---

## 로컬 데이터 저장 경로
- SQLite 카탈로그 / 해시 캐시 / 삭제 이력 DB: `%LocalAppData%\StorageAtlas\catalog.db`
- 앱 실행 시 디렉터리와 스키마가 자동으로 초기화됩니다.

---

## 사용 방법

### 1. 앱 실행 및 권한 설정
1. 빌드된 단일 실행 파일(`publish/win-x64-standalone/StorageAtlas.exe`)을 더블클릭하거나 `dotnet run --project src/StorageAtlas.Desktop/StorageAtlas.Desktop.csproj`로 실행합니다.
2. 기본적으로 **일반 권한**으로 실행됩니다. 시스템 드라이브(`C:\`)에서 접근 거부 스킵을 줄이고 싶다면 상단 툴바의 **`관리자 권한으로 다시 시작`** 버튼을 클릭해 UAC 승인을 거쳐 재실행할 수 있습니다. (UAC를 취소해도 일반 권한으로 그대로 계속 사용할 수 있으며, 관리자 권한에서도 보호 경로 삭제는 차단됩니다.)

### 2. 드라이브·폴더 스캔 및 오프라인 카탈로그 저장
1. 상단에서 연결된 내부 드라이브 또는 외장하드를 선택하거나 **`폴더 선택`**으로 특정 폴더를 지정한 뒤 **`스캔 시작`**을 누릅니다.
2. 스캔이 완료되면 좌측 폴더 트리가 **누적 용량 내림차순**으로 정렬되며, **`스캔 완료 시 자동 저장`**이 켜져 있으면 SQLite 오프라인 카탈로그에 스냅샷이 자동 저장됩니다.
3. 외장하드를 분리한 뒤에도 좌측 **저장된 카탈로그** 목록에서 `Offline` 배지가 붙은 스냅샷을 선택하고 **`스냅샷 불러오기`**를 누르면 트리 조회, 확장자 통계, **오프라인 검색** 탭의 파일명·확장자 검색을 그대로 사용할 수 있습니다. (오프라인 상태에서는 삭제 및 탐색기 열기가 안전하게 차단됩니다.)

### 3. 확장자 통계 확인 및 전용 창(`ExtensionFilesWindow`) 활용
1. 우측 **`확장자 통계`** 탭에서 누적 비율 막대와 8개 카테고리 카드(`영상`, `이미지`, `오디오`, `압축`, `문서`, `실행/바이너리`, `코드/설정`, `기타`)로 용량 비중을 확인합니다.
2. 원하는 카테고리 카드를 **한 번 클릭**하면 카드가 강조 표시되면서 하단 확장자 표가 해당 카테고리로 필터링되고, **전용 파일 창(`ExtensionFilesWindow`)**이 바로 열려 해당 카테고리의 실제 파일 목록을 보여줍니다. (같은 카드를 다시 클릭하거나 **`필터 해제`**를 누르면 전체 보기로 복귀합니다.)
3. 하단 확장자 표의 특정 확장자 행(예: `.mp4`, `(없음)`)을 **더블클릭**하거나 **`새 창에서 파일 보기`**를 눌러 특정 확장자 파일만 따로 조회·검색할 수 있습니다.

### 4. 중복 파일·미사용 파일·정리 추천 분석
- **`정리 추천` 탭**: 스캔 완료 후 자동 분석되며 상단 5개 요약 카드를 클릭해 유형별로 필터링할 수 있습니다.
  - **`임시·캐시·로그 (안전)`**: 비브라우저 앱의 임시·캐시·로그·덤프 파일만 포함됩니다.
  - **`로그인·브라우저 정보 (주의)`**: Chrome·Edge·Firefox·Whale·WebView2·Discord/Slack/Notion 등의 웹 캐시·쿠키·로그인·세션 파일이 안전 범위에서 별도 분리되어 표시됩니다.
  - **`오래된 설치 파일` / `대용량 미사용` / `오래된 대용량 압축`**: 용량과 미수정 기간 기준으로 확인 후 정리할 수 있습니다.
- **`중복 파일` 탭**: **`보호 경로(시스템 폴더) 제외`**를 유지한 채 **`중복 분석 시작`**을 누르면 3단계 SHA-256 + SQLite 해시 캐시로 중복 그룹을 찾습니다. 그룹 선택 후 **`중복본만 자동 선택 (원본 1개 유지)`**를 누르면 원본 1개를 남기고 사본만 안전하게 체크되며, **`선택 해제`**로 한 번에 초기화할 수 있습니다.
- **`미사용 파일` 탭**: 미사용 기간(90일/180일/365일/사용자 지정), 최소 크기, 기준 시각(`수정일` / `접근일`)을 설정하고 **`필터 적용`**을 누릅니다.

### 5. 일괄 선택(1페이지씩 삭제 vs 전체 페이지 삭제) 및 휴지통 이동
대용량 파일, 미사용 파일, 정리 추천 탭 및 `ExtensionFilesWindow` 하단에는 페이지네이션 바(`◀ 이전` / `1 / N 페이지` / `다음 ▶`, `페이지당: 50 / 100 / 200 / 500`)가 제공되며 두 가지 방식으로 정리할 수 있습니다.

1. **1페이지씩 확인하며 삭제**: **`현재 페이지 선택`**(또는 표 왼쪽 상단 헤더 체크박스)을 클릭해 현재 보고 있는 1페이지 항목만 선택한 뒤 **`선택 항목 휴지통으로 이동`**을 누릅니다.
2. **페이지 상관없이 한 번에 삭제**: **`전체 페이지 선택`**을 클릭해 현재 적용된 필터·검색 조건 내 모든 페이지 항목을 일괄 선택한 뒤 **`선택 항목 휴지통으로 이동`**을 누릅니다. (숨겨진 필터/검색 외 항목은 선택되지 않습니다.)
3. 삭제 버튼 왼쪽 배지(`선택: N개 (X GB)`)로 선택 개수와 확보 예정 용량을 확인한 뒤 실행하면 반드시 **휴지통 이동 확인 모달**이 열립니다. 다중 페이지 항목이나 `로그인·브라우저 정보`가 포함된 경우 주의 안내가 표시되며, 최종 확인 시 영구 삭제 없이 **Windows 휴지통으로만 이동**되고 결과가 **`삭제 이력`** 탭에 기록됩니다.
4. 파일 위치가 궁금할 때는 어느 목록이나 폴더 트리에서나 우클릭 메뉴 또는 **`탐색기에서 열기`** 버튼으로 Windows 탐색기에서 해당 파일을 바로 확인할 수 있습니다.
