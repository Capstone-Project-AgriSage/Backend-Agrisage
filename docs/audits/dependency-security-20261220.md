# Bản vá dependency Local — 20/12/2026

Đã dừng lượt Web cuối còn dở khi scan phát hiện dependency cần vá. Không dùng kết quả trước cập nhật để ký mốc source sau cập nhật. Manifest mới tại `D:/Capstone/.runlogs/local-accept20-security/final-source.json`, 206 file source/config/test, bốn HEAD giữ nguyên.

| Thành phần | Phiên bản trước | Phiên bản đã resolve sau vá |
|---|---|---|
| Management Vite | 8.3.1 | 8.3.8 |
| Farmer Web Vite | 8.2.2 | 8.2.6 |
| React Router/DOM | 7.18.3–7.18.4 | 7.18.8 |
| ws | 7.5.13 | 7.5.16 |
| source-map-js | 1.2.1 | 1.3.0 |
| Microsoft.Bcl.Cryptography | 10.0.2, transitive | 10.0.16, central version và reference Infrastructure |
| Toolchain kiểm thử Local | .NET SDK10.0.401/runtime10.0.12 | SDK10.0.405/runtime10.0.16 trong thư mục riêng |

Giữ nguyên major/minor Vite đã cài bằng giới hạn bản vá `~8.3.7` và `~8.2.5`; Router dùng `~7.18.5`. Không dùng `--force`, không chạy lifecycle script khi cài npm. Lockfile ghi phiên bản thực tế. Những thay đổi này không sửa năm quyết định nghiệp vụ.

Nguồn bản vá: [Vite](https://github.com/advisories/GHSA-p4f5-76q4-ffq7), [React Router](https://github.com/advisories/GHSA-qhgm-jj2j-75wj), [ws](https://github.com/advisories/GHSA-37g9-w4hg-h9qr), [source-map-js](https://github.com/advisories/GHSA-68fv-2mgg-jv7q), [Microsoft](https://github.com/advisories/GHSA-jhxf-6qff-p2jg), [metadata phát hành .NET](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json). Cảnh báo package không tự chứng minh đường tấn công tương ứng đang được AgriSage sử dụng; không thực hiện khai thác thử.

SDK được tải từ artifact Microsoft trong metadata và kiểm tra SHA-512 trước giải nén tại `D:/Capstone/.tools/dotnet-10.0.405`. Không thay cài đặt .NET toàn máy. API có `RuntimeFrameworkVersion=10.0.16`; kiểm tra thực tế xác nhận host cũ từ chối khởi chạy (`old-runtime-refused.json/.log`). Các runner sau vá đặt DOTNET_ROOT/PATH tới SDK riêng bằng `local-accept20-security/use-sdk.ps1`. Khi chạy ngoài runner này, máy cần có runtime10.0.16 trở lên.

Build API sau vá: 0 lỗi/0 cảnh báo; Unit1432 đạt/0 lỗi/0 skip (`local-accept20/backend-unit-security-final.log`, `unit-security-final.trx`). Hai Web type check/build đạt. npm audit hai Web và NuGet audit hiện không còn package bị cảnh báo (`local-accept20/*dependency-audit-patched.json`). Kiểm tra riêng 163 dependency hosted của Flutter với API advisory Pub hoàn tất 0 lỗi lookup, 0 phiên bản nằm trong khoảng bị ảnh hưởng (`local-accept20-security/mobile-dependency-audit.json`). Không suy rộng kết quả Pub sang Android Maven hay toàn bộ SDK. Parser hỗ trợ ECOSYSTEM của Pub và trường event null; các lần parser chưa hỗ trợ được giữ riêng, không tính đạt.

Regression cuối sau vá đã hoàn tất trên cùng manifest source: Backend Unit 1.432 đạt; Integration chung 2.090 đạt, 0 lỗi và 4 test Storage/AI bị chặn; Web 88/88 script đạt; Native 7 target/10 stage/11 testWidgets đạt; Mobile Unit 1.051 và Live 127 đạt. Build/lint/type check hai Web, Mobile analyze và APK Debug Local đạt. Golden vẫn 164 đạt/78 lỗi; 258 baseline giữ nguyên, chưa được phê duyệt. Không kết luận nghiệm thu toàn bộ. Xem [báo cáo cuối](local-acceptance-20261220.md) và [ma trận phạm vi thực tế](D:/Capstone/.runlogs/local-accept20-security/ACCEPTANCE-MATRIX.md); các biến thể UI chưa thực thi được ghi riêng, không suy diễn từ kết quả API.
