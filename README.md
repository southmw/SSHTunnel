# SSHTunnel

SSH 서버(예: 라즈베리파이, NAS, 사내 리눅스 서버, 클라우드 VM)에 **ID/비밀번호로 접속하고, 포트 포워딩 터널을 만들고, PC에서 클라이언트를 여는** 과정을 버튼 하나로 처리하는 Windows 데스크탑 앱입니다.

- WPF (.NET 10) + [WPF-UI](https://github.com/lepoco/wpfui) (Windows 11 스타일) + [SSH.NET](https://github.com/sshnet/SSH.NET). 외부 `ssh.exe`가 필요 없습니다.
- 서버 프로필을 여러 개 저장합니다 (호스트, SSH 포트, 아이디, 비밀번호, 터널 목록). 변경 사항은 자동으로 저장됩니다.
- 터널 방식: 로컬(-L), 리버스(-R), SOCKS5 프록시(-D)
- 비밀번호는 Windows DPAPI(현재 사용자 계정)로 암호화해 저장합니다.
- 호스트 키 지문을 확인합니다. 처음 접속할 때 묻고, 키가 바뀌면 경고합니다.
- Keep-alive와 자동 재연결을 지원합니다 (재시도 간격은 최대 60초).
- 창을 닫아도 **트레이에 남아** 터널을 유지합니다. 트레이 아이콘 색으로 연결 상태를 보여주고, 끊김이나 재연결은 알림으로 알려줍니다.
- 다크, 라이트, 시스템 설정 따름 테마를 지원합니다.
- 한 번에 하나만 실행됩니다. 다시 실행하면 이미 떠 있는 창을 보여줍니다.

설계 문서: [docs/design.md](docs/design.md)

## 실행

```bash
# 개발 실행
dotnet run --project src/SSHTunnel

# 전체 빌드 (앱 + 테스트)
dotnet build src/SSHTunnel.sln

# 단일 exe 배포 (.NET 10 Desktop 런타임 필요)
dotnet publish src/SSHTunnel -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:ContinuousIntegrationBuild=true -o publish
```

`ContinuousIntegrationBuild=true`는 exe의 디버그 정보에 빌드한 PC의 폴더 경로 대신 `/_/src/...`를 넣습니다. 릴리스에 올리는 exe는 이 옵션으로 빌드합니다.

설정은 `%APPDATA%\SSHTunnel`에 저장됩니다.

| 파일 | 내용 |
| --- | --- |
| `profiles.json` | 서버 프로필과 터널 (비밀번호는 DPAPI 암호문) |
| `settings.json` | 테마 |

## 사용법

1. 왼쪽 **프로필**에서 서버를 고르거나 [추가]합니다.
2. **접속 정보**에 호스트, SSH 포트, 아이디, 비밀번호를 입력합니다.
3. **터널**에서 [터널 추가]를 누르고 대화상자에서 설정합니다. 기존 터널은 행을 더블클릭하거나 ⋯ 메뉴로 편집, 복제, 삭제합니다.
4. 상단의 **[연결]**을 누릅니다. 처음 접속할 때는 호스트 키 지문을 확인하는 대화상자가 뜹니다.
5. 터널 행의 **[열기]**를 누르거나, 터널 설정에서 "연결되면 자동으로 열기"를 켜 둡니다.

- 창의 X 버튼은 앱을 **트레이로 숨깁니다**. 완전히 끝내려면 트레이 아이콘을 오른쪽 클릭하고 [종료]를 누릅니다.
- 오류가 나면 아래쪽 로그가 자동으로 펼쳐집니다.
- 테마는 상단 오른쪽 ◐ 버튼에서 바꿉니다.

### 터널 방식 고르기

| 방식 | 언제 쓰나 | 예시 |
| --- | --- | --- |
| **로컬 (-L)** | PC에서 서버의 서비스에 접근할 때 (가장 흔한 경우) | PC `localhost:8080` → 서버 `localhost:80` (웹), `5901` → `5900` (VNC) |
| **리버스 (-R)** | 서버가 PC의 서비스에 접근해야 할 때 | 서버 `localhost:9000` → PC `localhost:3000` (PC에서 돌리는 개발 서버를 서버가 호출) |
| **SOCKS5 (-D)** | 서버를 경유해 서버 쪽 내부망의 여러 기기에 접근할 때 | 브라우저 프록시를 `socks5://127.0.0.1:1080`으로 설정 |

- **대상 호스트**는 -L이면 *서버 기준* 주소입니다. 서버 자신은 `localhost`, 서버와 같은 네트워크의 다른 기기는 `192.168.0.1`처럼 입력합니다. -R이면 *PC 기준* 주소입니다.
- **다른 기기에서도 접속 허용**은 0.0.0.0에 바인딩합니다. 끄면 본인 PC(또는 서버)만 쓸 수 있으므로 꺼 두기를 권장합니다.

### 클라이언트 실행 명령

URL이나 `프로그램 인수` 형식으로 입력합니다. `{port}`는 수신 포트, `{user}`는 아이디, `{host}`는 `localhost`로 바뀝니다.

| 프리셋 | 명령 |
| --- | --- |
| 웹 브라우저 (HTTP) | `http://localhost:{port}` |
| 웹 브라우저 (HTTPS) | `https://localhost:{port}` |
| 원격 데스크톱 (xrdp) | `mstsc /v:localhost:{port}` |
| VNC | `vncviewer localhost::{port}` (VNC Viewer가 PATH에 있어야 합니다. 없으면 전체 경로를 따옴표로 감싸 입력하세요) |
| SSH 터미널 | `cmd /k ssh -p {port} {user}@localhost` |
| 실행 안 함 | (빈 값) |

터널 편집 대화상자에서 프리셋을 고르고 [적용]을 누르면 명령이 채워집니다. -L 터널이면 대상 포트도 프리셋에 맞게 바뀝니다 (예: HTTPS는 443).

## SSH 서버 쪽 준비 (OpenSSH)

`/etc/ssh/sshd_config`에 다음 값이 필요합니다. 대부분의 배포판은 기본값이 이미 이렇게 되어 있습니다.

```text
PasswordAuthentication yes     # ID/비밀번호 로그인
AllowTcpForwarding yes         # 터널 허용 (기본값 yes)
GatewayPorts clientspecified   # -R에서 "다른 기기에서도 접속 허용"을 쓸 때만 필요
```

바꾼 뒤에는 sshd를 재시작합니다.

```bash
sudo systemctl restart ssh     # Debian, Ubuntu, Raspberry Pi OS
sudo systemctl restart sshd    # RHEL, Fedora, Arch
```

호스트 키 지문은 서버에서 이렇게 확인할 수 있습니다.

```bash
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
```

### 외부 네트워크에서 접속하려면

공유기에서 **외부 포트(예: 22022) → 서버:22** 포트포워딩을 설정합니다. 앱에는 공인 IP(또는 도메인)와 22022를 입력합니다. 이렇게 하면 SSH 포트 하나만 외부에 열고, 나머지 서비스(웹, VNC 등)는 모두 터널로 접근할 수 있습니다.

> ⚠ 비밀번호 로그인을 인터넷에 노출하면 무차별 대입 공격을 받습니다. 추측하기 쉬운 계정 이름(root, admin, pi 등)은 쓰지 말고, `PermitRootLogin no`, 긴 비밀번호, `fail2ban`을 적용하세요.

## 테스트

`tests/SSHTunnel.SmokeTests`에는 두 가지 검사가 있습니다.

| 명령 | 내용 |
| --- | --- |
| `dotnet run --project tests/SSHTunnel.SmokeTests` | 가짜 SSH 서버를 상대로 실제 터널을 만들어 검증합니다. 인증 실패, 호스트 키 거부와 변경 감지, -L/-D/-R 데이터 전달, 포트 충돌, 강제 끊김 후 자동 재연결, 해제 후 포트 닫힘, DPAPI |
| `dotnet run --project tests/SSHTunnel.SmokeTests -- ui` | 화면 밖에 창을 그려 XAML과 바인딩 오류, 테마 전환, 로그 접기, 펼친 로그의 레이아웃, 편집 대화상자, 트레이로 숨기기를 확인합니다. ViewModel의 편집 취소/저장, 검증, 자동 저장, 테마 저장, 중복 실행 방지도 확인합니다. 임시 폴더를 쓰므로 실제 설정은 건드리지 않습니다 |

화면 레이아웃을 눈으로 확인하려면 `SSHTUNNEL_SNAPSHOT_DIR` 환경 변수에 폴더를 지정하고 `-- ui`를 실행합니다. 로그를 접은 상태와 펼친 상태의 창이 PNG로 저장됩니다.

터널 검사는 테스트 서버가 먼저 떠 있어야 합니다.

```bash
python -m venv .venv && .venv/Scripts/pip install paramiko
.venv/Scripts/python tests/SSHTunnel.SmokeTests/fake_ssh_server.py 2222 2223 &   # 테스트 서버 (tester / test-password)
.venv/Scripts/python tests/SSHTunnel.SmokeTests/fake_ssh_server.py 2224 2225 &   # 호스트 키가 다른 서버
mkdir -p www && echo hello-from-server > www/index.html
python -m http.server 18080 --bind 127.0.0.1 --directory www &
```

## 아이콘

`src/SSHTunnel/Assets/app.ico`는 `tools/make_icon.py`로 만듭니다. 생성된 파일을 저장소에 커밋하므로 빌드할 때는 Python이 필요 없습니다.

```bash
pip install pillow
python tools/make_icon.py --preview icon-preview   # 크기별 미리보기도 함께 저장
```

## 구조

```text
src/SSHTunnel.sln              솔루션 (Visual Studio에서 이 파일을 엽니다)
src/SSHTunnel/
  Models/        ServerProfile, TunnelRule, AppSettings
  Services/      TunnelSession (SSH 연결, 포워딩, 재연결), ProfileStore, SettingsStore, CredentialProtector (DPAPI),
                 ClientLauncher, ThemeService, TrayIconService, SingleInstance, AppPaths
  ViewModels/    MainViewModel, TunnelEditorViewModel (CommunityToolkit.Mvvm)
  Views/         TunnelEditorDialog, 변환기
  Themes/        AppResources (공통 스타일), Status.Light / Status.Dark (상태 색)
  Assets/        app.ico
tests/SSHTunnel.SmokeTests/   Program.cs (터널), UiCheck.cs (화면, ViewModel), fake_ssh_server.py
tools/make_icon.py
docs/design.md
```

## 라이선스

[MIT](LICENSE). 사용하는 라이브러리 [WPF-UI](https://github.com/lepoco/wpfui), [SSH.NET](https://github.com/sshnet/SSH.NET), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)도 모두 MIT 라이선스입니다.
