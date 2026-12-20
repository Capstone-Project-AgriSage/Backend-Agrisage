# AgriSage · Nghiệm thu kỹ thuật công nợ · 19/12/2026

**Chưa nghiệm thu toàn bộ.** Bản này bổ sung [ma trận lần trước](credit-acceptance-20261219.md) trên bốn kho mã Local. Bằng chứng mới được lưu ngoài Git tại [accept19](D:/Capstone/.runlogs/accept19). Dữ liệu thử, đồng Việt Nam, ngày nghiệp vụ Việt Nam. Không coi fixture hay xác nhận trên tài khoản demo là giao dịch thực.

## Phạm vi và quy tắc

Giữ đủ năm quyết định. Lãi trong hạn theo tháng và lịch miễn, lãi trễ theo ngày trên gốc, chặn theo ngưỡng và ngoại lệ được phép. Đơn CREDIT giao một chuyến. Trả hàng giảm tối đa gốc còn nợ và giữ lãi đã ghi. Hạn mức trừ gốc, lãi đã ghi chưa thu và khoản giữ đang hoạt động. Giữ quy tắc tạm dừng lãi kỳ khiếu nại. Không thay đổi nghiệp vụ này để chạy test.

Đ là đạt ở đúng bước ghi trong ô. C là chưa đạt. N là chưa chạy hoặc còn thiếu bằng chứng cho cả luồng. — là ngoài vai trò của bước đó. Dấu * dẫn về bằng chứng lần trước theo từng hàng của ma trận gốc. Bằng chứng backend không thay cho thao tác UI.

| Nghiệp vụ | Management Web | POS | Farmer Web | Farmer Mobile | Chứng cứ hoặc giới hạn |
|---|---|---|---|---|---|
| Cấu hình hạn mức và kế hoạch | Đ* | Đ* | Đ chọn lịch đơn 3, 4 | Đ* xem lịch | Không khẳng định miễn lãi tháng đầu cho hạng 0 tháng |
| Mua chịu tại quầy | Đ* | Đ* | Đ* xem | Đ* xem | Kế thừa ba kế hoạch |
| Mua chịu từ giỏ, giao nhà | Đ xác nhận và giao | — | Đ địa chỉ, giỏ, đặt đơn | Đ đặt đơn 6 cuối vụ trên Android, xác minh giao qua Management và SQL | shop-cart, shop-address, shop-buy, shop-mgrConfirm, shop-mgrDispatch2, shop-online |
| Trả góp | Đ xem 3 kỳ | Đ* | Đ đặt 2 và 3 kỳ | Đ* preview | shop-plan, shop-buy3ok, shop-mgrPlan. Đơn 4 chỉ kiểm trước xác nhận |
| Giữ và sử dụng hạn mức | Đ giữ 600.000 khi xác nhận | Đ* | Đ xem sau giao | N xuyên suốt | Đơn 3 phân hai kỳ 300.000, giữ về 0 khi nhận |
| Giao COD khi đang nợ | Đ* | Đ* | Đ* | N | COD riêng không tăng nợ |
| Thu một phần, tất toán | Đ* | Đ* | Đ trả một phần và tất toán mô phỏng | Đ* trả hết mô phỏng | Chưa có payOS sandbox |
| Quá hạn, ngưỡng, ngoại lệ | Đ* | Đ* | Đ khóa rồi mở lại | N UI vượt ngưỡng | Test Mixed_ages xác minh hai tuổi nợ và biên ngày 7, 8 |
| Gia hạn, miễn lãi | Đ chuyển vụ và Đ* giãn tháng | — | Đ gửi, xem hạn mới, N miễn lãi | N đầy đủ | Tách nghiệp vụ chuyển vụ và giãn tháng |
| Khiếu nại, khôi phục lãi | N | — | N | N | Thiếu vòng đời trên UI |
| Đổi tại quầy và quyết toán riêng | Đ* | Đ* | Đ* | N toàn trình | +40.000, −60.000, ngang giá. Cạnh tranh giao dịch xem race.log |
| Đổi tại nhà trên đơn CREDIT | Đ duyệt, bàn giao, nhận cũ và giao mới | — | Đ yêu cầu, kiểm tra sau đổi | N toàn trình | shop-submitHome, shop-mgrApprove, shop-mgrReplacement, shop-doorstep, shop-checkCredit. Chọn người kiểm qua video trong fixture, không gọi video thật |
| Trả COD tại nhà, nhập kho, hoàn | Đ duyệt, phân công, lấy hàng, nhận, kiểm, hoàn | — | Đ tạo phiếu | N toàn trình | shop-returnHome, shop-mgrRet, shop-mgrAssignRet, shop-pickup, shop-mgrReceive, shop-mgrRefund, shop-mgrRefundDone |
| Báo cáo và xuất Excel | Đ 4 mốc | — | Đ xem nợ sau đổi | N đối chiếu đầy đủ | proof24.txt. Chưa có chiết khấu khác 0 trong bốn mốc này |
| Golden | — | — | — | C | Không tự duyệt ảnh chuẩn |
| Storage thật, payOS sandbox | N | N | N | N | Kho ảnh loopback và gateway mô phỏng chỉ phục vụ Local |

## Sửa lỗi và kiểm tra thực tế

- Backend có thêm test hai khoản quá hạn. Tổng quá hạn 5.100.000 giữ nguyên khi một khoản qua ngày thứ 8, chỉ lúc đó trả OVERDUE_DEBT. Các client không gán toàn bộ số tiền cho nhóm vượt ngưỡng.
- Hộp xác nhận Management từng hiển thị hạn cuối vụ 19/03 dù kỳ đầu 19/01. Nay lấy các kỳ của đơn đã chọn và chỉ dùng hạn chung với đơn không có kế hoạch. [Trước](D:/Capstone/.runlogs/accept19/onlinefefo.png) và [sau](D:/Capstone/.runlogs/accept19/onlinemgrPlan.png) dùng hai đơn cùng giá, khác số kỳ. Đơn 4 cho 200.000, 203.000, 203.000. Dòng lãi 0, 3.000, 3.000 là dự kiến, không nhập thẳng vào gốc.
- Đổi hàng một chuyến trên đơn mua chịu làm tăng nợ 40.000. Farmer Web đã bỏ yêu cầu trả thêm bằng tiền và lọc EXCHANGE_CREDIT khỏi tiền hoàn thực tế. Management không gọi mọi khoản chênh lệch là thu hoặc hoàn. [Kết quả Farmer](D:/Capstone/.runlogs/accept19/onlinecheckCredit.png). Không áp dụng cơ chế trả chênh lệch riêng tại quầy cho chuyến đổi này.
- Luồng trả nợ tự động trên Mobile và Web chặn gửi khi đang chờ, lỗi hoặc không phân bổ đủ. Mobile thử lại sau lỗi, kiểm tra số dư lệch. Chọn một khoản thủ công vẫn do backend kiểm tra số tiền khi ghi. Phần xem trước không khóa số dư.
- Mobile sửa thông báo tạm khóa, quá hạn và hướng dẫn trả hàng, sửa dữ liệu ảnh và địa chỉ của ca đổi hàng, nạp font và tách thời gian chờ API khỏi đồng hồ widget. Web và Mobile sửa nội dung hứa miễn lãi mặc định khi cấu hình có thể là 0 tháng.

## Đối soát sổ và kho

Số dưới đây là tổng của cửa hàng demo theo tháng tại từng thời điểm, không phải giá trị một đơn. [Bằng chứng tính lại](D:/Capstone/.runlogs/accept19/proof24.txt) · [Giá từng đơn](D:/Capstone/.runlogs/accept19/prices19.csv) · [Biến động kho](D:/Capstone/.runlogs/accept19/stock19check.csv).

| Mốc | Dư gốc | Thu ròng | Doanh thu thuần | Lãi gộp trước trả | Số đối chiếu Excel |
|---|---:|---:|---:|---:|---:|
| Giao đơn 3 | 11.600.000 | 4.200.000 | 1.800.000 | 450.000 | 130 |
| Đổi 600.000 lấy 640.000 | 11.640.000 | 4.200.000 | 1.840.000 | 640.000 | 130 |
| Hoàn COD 600.000 | 11.640.000 | 3.600.000 | 1.240.000 | 640.000 | 130 |
| Tất toán DEMO-0002 | 6.640.000 | 8.600.000 | 1.240.000 | 640.000 | 124 |

Dữ liệu ở shop, door, return19 và paid19 có ledger.csv, debt.json, revenue.json, ảnh KPI, workbook Local và verify.log. Mỗi mốc kiểm SQL, API, hai KPI ở giao diện và toàn bộ giá trị số trong các trang tính đối chiếu. Mỗi lần có 8 kiểm tra SQL không phát hiện vi phạm. Tính lại 8 dòng biến động của 2 lô. Mỗi lô còn 4.950 đơn vị, không giữ hàng, giá vốn tồn 44.550.000. Tổng giá vốn xuất 1.800.000, nhập lại 900.000. Lãi gộp trước trả là 2.440.000 − 1.800.000. Không diễn giải thành lãi sau trả. Phiếu RF-20261219-0002 từ chờ hoàn tới đã hoàn, không gộp khoản bù trừ đổi hàng cùng mệnh giá.

## Tài liệu chờ cập nhật

Giữ bảng đối chiếu Use Case và Test Case tại [bản gốc](credit-acceptance-20261219.md). Chưa xác thực phiên bản phê duyệt của tài liệu. TC4106 lưu riêng khác biệt về thứ tự bù hàng và giảm nợ. TC4107 và TC4109 tách đổi tại quầy khỏi quyết toán. TC4108 ngang giá. Cần ghi bổ sung quy trình một chuyến tại nhà, khoản tăng ghi nợ, phân biệt bù trừ với hoàn bằng tiền, lịch trả theo đơn và ngưỡng quá hạn. EX-8 và SRS trong Final Report FA26SE223 là khác biệt lịch sử ngoài tiêu chí nghiệm thu Local. Không sửa DOCX hoặc Excel chính thức.

## E2E bổ sung trên Local

- Android emulator, tài khoản demo, API loopback. [Test đặt hàng](D:/Capstone/Farmer-Mobile/integration_test/local_online_credit_test.dart) mở sản phẩm bằng đường dẫn nội bộ, thao tác giỏ, địa chỉ, mua chịu theo vụ và xác nhận. [Log Android đã loại dữ liệu phản hồi](D:/Capstone/.runlogs/accept19/onlineAndroid.log). Management xác nhận đơn 6, xuất và giao thành công. [Driver giao hàng](D:/Capstone/.runlogs/accept19/shop-androidHome.log) và [kết quả SQL](D:/Capstone/.runlogs/accept19/online-proof.txt) ghi FARMER_MOBILE, COMPLETED, DELIVERED, một khoản SEASON_END 600.000 hạn 19/03/2027. DB mshop19 tách khỏi shop19 nên không cộng đơn này vào bảng tài chính bên trên.
- Farmer Web, DEMO-0002 trễ 60 ngày, còn hạn mức 15 triệu. [Khóa lựa chọn](D:/Capstone/.runlogs/accept19/onlinelatecheckout.png), gửi yêu cầu do mất mùa, [chủ cửa hàng đồng ý](D:/Capstone/.runlogs/accept19/onlinemgrGrant.png), [mở lại lựa chọn](D:/Capstone/.runlogs/accept19/onlineafterCredit.png). SQL giữ hạn gốc 20/10/2026, hạn mới 19/03/2027, APPROVED một lần, dư 5 triệu. Mẫu này không có lãi. Sửa nội dung Management vì chuyển vụ không tự miễn lãi, dịch vụ có bước ghi nhận lãi trước khi chuyển. Bằng chứng thao tác có trước sửa câu chữ.
- Trả tự động theo hạn cũ nhất trên Farmer Web. [Trả một phần](D:/Capstone/.runlogs/accept19/onlinerepayPartial.png) và [tất toán](D:/Capstone/.runlogs/accept19/onlinesettleFull.png). [Sổ và phân bổ](D:/Capstone/.runlogs/accept19/paid-ledger.txt) cho đúng hai bút toán giảm 1 triệu và 4 triệu, không trùng, số dư lần lượt 4 triệu và 0. [Trạng thái cuối](D:/Capstone/.runlogs/accept19/settled.txt) PAID, UI khôi phục 20 triệu khả dụng. Nhãn PAYOS_WEBHOOK trong DB do simulate-paid tại Local. Không có webhook nhà cung cấp thật.
- Mobile hiển thị giá mới cao hoặc thấp hơn khi ghi nợ, tránh hứa thu hoặc hoàn tiền mặt. Bổ sung kiểm tra cả ba dấu chênh lệch, giữ nguyên quyết toán riêng tại quầy. Loại URL, nội dung phản hồi và lỗi có thể chứa dữ liệu cá nhân ra khỏi log Dio. Test kiểm tra HTTP 200 và 400. Chưa chạy lại trên thiết bị sau hai sửa đổi cuối này.

## Regression và kiểm tra ảnh

[Danh sách 256 ca](D:/Capstone/.runlogs/accept19/tests-final.md) gồm **174 đạt, 78 chưa đạt, 4 chưa chạy**. 174 gồm 164 kiểm tra visual và 10 chẩn đoán Local. Trong bốn ca thiếu điều kiện, một ca ảnh giao hàng liên quan trực tiếp, hai ca lưu trữ khác và một đánh giá AI ngoài công nợ. Không cộng lại các lần chạy trùng.

| Nhóm | Kết quả | Bằng chứng trong accept19 |
|---|---|---|
| Backend Unit | 1.432 đạt | all19.log, bước build Integration cùng lượt gặp khóa DLL, chạy riêng sau đó |
| Hai web | lint, TypeScript và build đạt | Farmer-Web-check22.log, Management-Webs-check23.log. Build Management cảnh báo chunk trên 500 kB |
| Farmer Web Chrome, API giả lập | 11 đổi và 14 trả đạt | exchanges-browser24.log, returns-browser24.log |
| Mobile mặc định | 1.050 đạt, 369 ca cần bật riêng | an24.log không có lỗi, reg24.jsonl |
| Mobile live theo nhóm | 127 đạt với API Local | 10 bộ, gồm utf-inventory sau sửa fixture, không phải 127 lượt chạy emulator |
| Mobile visual | 164 đạt, 78 lỗi so ảnh | golden24.jsonl, bao gồm 70 ca cỡ chữ đạt |

[Thống kê và SHA-256](D:/Capstone/.runlogs/accept19/revision-results.txt) · [78 ca](D:/Capstone/.runlogs/accept19/cases78.md) · [114 cặp Before/After](D:/Capstone/.runlogs/accept19/before-after/index.html). 46 ca ảnh chuẩn cũ, 20 ca đổi có chủ đích, 8 ca có lỗi đã sửa và 4 ca trộn với thay đổi dữ liệu. Phân theo ảnh có 64 chuẩn cũ chủ yếu về định dạng tiền, 36 thay đổi có chủ đích, 8 ảnh sau sửa lỗi và 6 ảnh phụ thuộc dữ liệu. 12 ảnh kết quả đã thay đổi so với lần thu ban đầu. Chưa có bằng chứng quy riêng sai lệch cho môi trường. Phân loại là đề xuất để duyệt, không xác nhận mọi khác biệt pixel đều hợp lệ.

Đề xuất duyệt theo màn hình ở cả hai chiều rộng. Ưu tiên bốn cặp màn hình đã sửa, kiểm tra lời nhắc quá hạn, trạng thái tạm khóa, lỗi xem trước trả nợ và trợ giúp. Với nhóm tiền tệ kiểm tra xuống dòng và cắt số. Với đổi trả cần kiểm tra ảnh đính kèm và vị trí cuộn trước khi duyệt. Chỉ thay từng ảnh được chấp thuận. Ảnh chuẩn hiện khớp byte với bản lưu trước khi sửa.

## Rà soát, an toàn và phục hồi

- [Kiểm kê thay đổi](D:/Capstone/.runlogs/accept19/review-latest.md) trên bốn kho mã gồm tệp mới và thay đổi theo HEAD. git diff HEAD --check đạt cả bốn. Điểm cần chú ý gồm IgnoreQueryFilters trong seed demo để tránh chèn lại chủ cửa hàng và bảng giá, SQL ở hai migration và test an toàn tiền. Quét tự động không chứng minh từng dòng đã được review, không bao phủ bí mật trong mọi log. Chưa hoàn thành review thủ công toàn diff và đo tải theo ngưỡng hiệu năng.
- Kiểm tra quyền chủ cửa hàng, phân quyền động, tách dữ liệu nông dân, giới hạn chiết khấu, khóa giao dịch đồng thời, tranh chấp thu và giảm nợ, gia hạn trùng, giao lại, giới hạn trả vượt, retry khi ghi kho thất bại. Xem resume.log, dyn.log, delegated.log và [race.log](D:/Capstone/.runlogs/accept19/race.log). Chỉ xác nhận các kịch bản đã chạy. Không suy rộng thành kết luận an toàn cho giao dịch thật.
- Đối chiếu lại SHA-256 của sale972.digest, recover19.digest và roundtrip.digest đều bằng 04107B6F6B51BF2D734891583E6A1ED8670D61B90AF1FA79F67080C2FD5E0F09. Bằng chứng kế thừa gồm pg_dump và restore 103 bảng, 1.425 dòng, Down rồi Up PreserveInterestBreaks. Ca có tháng miễn lãi bị chặn Down theo thiết kế. Chưa xác minh toàn cụm, sequence, quyền, khôi phục file và dữ liệu lịch sử ở môi trường đích. Không rollback để đổi nghiệp vụ.

## Kết quả cuối lượt chạy và blocker

- [Integration](D:/Capstone/.runlogs/accept19/resume.log) chạy 2.093 ca trong 23 phút. **2.062 đạt, 27 lỗi, 4 chưa chạy**. [Đối chiếu theo tên](D:/Capstone/.runlogs/accept19/retries.tsv) cho thấy đủ 27 đạt ở lượt riêng có dữ liệu nền. Bốn ca khách hàng và phân quyền trong delegated.log, năm quyền động trong dyn.log, 18 tồn kho trong lotsstaff.log. Bản sao ban đầu thiếu cửa hàng, admin và thành viên. Chỉ bổ sung chủ cửa hàng vẫn thiếu nhân viên bán hàng đang hoạt động, lotsowner.log còn lỗi một ca. Không gộp thành một lượt đạt. Cần bộ dữ liệu lặp lại được cho từng nhóm, kể cả nhóm yêu cầu schema trống.
- Các lần chạy trước có lỗi cấu hình Local, đường dẫn build, khóa DLL và gián đoạn tài nguyên. Không dùng full19, integration19 và final19 để tính số đạt. Các ca tồn kho live dùng lại đúng mã sản phẩm cửa hàng, font thật và API Local. Không loại bỏ ca lỗi.
- [Thu nợ Management](D:/Capstone/.runlogs/accept19/onlinedebtCollection.png) khớp phiếu 0004 và 0005. [Đối soát lần bốn](D:/Capstone/.runlogs/accept19/paid19/verify.log) ban đầu vướng giả định cố định 130 ô. Sau tất toán bảng tuổi nợ còn ba dòng với số dư 640.000, 2.000.000 và 4.000.000. Đã đối chiếu riêng với SQL, kiểm đủ 106 ô khác và 18 ô tuổi nợ. Tổng bốn mốc 514 giá trị. Tổng thu 9.200.000 trừ hoàn 600.000 còn 8.600.000. Doanh thu thuần không tăng do thu nợ.

**Local chưa nghiệm thu.** Cần duyệt ảnh theo nhóm, hoàn tất các ô N, chạy lại regression với fixture phù hợp, review từng thay đổi còn lại, đo hiệu năng và đối chiếu thêm trường hợp có chiết khấu. Chưa có vòng đời đầy đủ trên thiết bị cho đổi trả tại nhà, gia hạn, khiếu nại và thanh toán. Không dùng SRS hoặc riêng khác biệt EX-8 làm blocker.

**Dev chưa nghiệm thu.** Không ghi lên Dev hay Supabase. Cấu hình Storage hiện có trỏ tới môi trường không được phép upload và xóa. Cần bucket thử độc lập được phép cho chứng từ giao hàng, ảnh danh mục và ảnh riêng. Chưa có payOS sandbox được xác minh kèm callback thử. Ngoài công nợ còn thiếu AGRISAGE_AI_EVAL_DIR, ảnh gán nhãn và cấu hình đánh giá mô hình.

**Production chưa nghiệm thu.** Chưa có bằng chứng triển khai, kiểm quyền, hiệu năng, phục hồi dữ liệu và tích hợp tại môi trường đích. Chưa cho phép phát hành dựa trên kết quả này. Không thay đổi dữ liệu dùng chung, không giao dịch tiền thật, commit hoặc push.
