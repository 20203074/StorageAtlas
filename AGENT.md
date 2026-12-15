# StorageAtlas Agent Rules

## 1. Project Overview
- Windows 내부 드라이브 및 외장하드 전체를 스캔하고, SQLite 오프라인 카탈로그로 저장공간을 분석·관리하는 데스크톱 앱.
- Tech Stack: C# (.NET 8, `net8.0-windows`), WPF (MVVM), SQLite (`Microsoft.Data.Sqlite`), xUnit.

## 2. Architecture Boundaries (Strict)
- `StorageAtlas.Domain`: 외부 NuGet 패키지 및 `System.Windows` 참조 금지. 순수 C# 모델, 정책, 인터페이스만 작성.
- `StorageAtlas.Infrastructure`: 파일 I/O, Win32 API(볼륨 시리얼 조회 등), SQLite 쿼리, 해시 계산만 담당. UI 참조 금지.
- `StorageAtlas.Application`: 스캔 흐름 제어, 분석 로직(중복/대용량/미사용 파일) 담당.
- `StorageAtlas.Desktop`: WPF View/ViewModel만 담당. 파일시스템 직접 접근(`Directory.GetFiles` 등) 금지.

## 3. Safety & File System Rules (Critical)
- **Read-Only Default**: Phase 1~2에서는 파일 삭제/이동/수정 코드를 절대 작성하지 않는다.
- **No Permanent Delete**: Phase 3 삭제 기능 구현 시에도 `File.Delete` / `Directory.Delete` 직접 호출 금지. 반드시 Windows 휴지통 이동 API(`RecycleBinDeleter`)만 사용한다.
- **Protected Paths**: 아래 경로 및 하위 항목은 삭제 대상에서 무조건 제외한다.
  - `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)`, `$Recycle.Bin`, `System Volume Information`, 드라이브 루트(`C:\` 등).
- **Reparse Points**: 심볼릭 링크 및 정션 포인트(`FileAttributes.ReparsePoint`)는 무한 루프와 용량 중복 계산을 막기 위해 절대 내부로 진입하지 않는다.
- **Exception Handling**: `UnauthorizedAccessException`, `PathTooLongException`, `IOException`(외장하드 강제 분리 포함) 발생 시 앱이 중단되지 않도록 해당 항목만 스킵하고 스캔 경고 로그에 기록한다.
- **Volume Identification**: 외장하드는 드라이브 문자(`E:\`)가 아닌 볼륨 시리얼 번호(Volume Serial Number) 기준으로 식별한다.

## 4. Coding & Verification Standards
- 모든 장시간 작업(스캔, 해시 계산, DB 저장)은 `async/await`, `CancellationToken`, `IProgress<T>`를 지원해 UI 프리징을 방지한다.
- 새로운 기능을 구현하면 반드시 `StorageAtlas.Tests`에 단위 테스트를 추가하고 `dotnet test` 실행 결과를 보고한다.
- 파일 삭제나 DB 스키마 변경 등 파괴적 작업 전에는 반드시 사용자에게 확인을 받는다.