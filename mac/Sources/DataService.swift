import Foundation
import Darwin

enum DataHealth: Int {
    case connecting = 0
    case live = 1
    case fallback = 2
    case offline = 3
}

struct GoldQuote {
    var instrument: GoldInstrument
    var price: Double = 0
    var change: Double = 0
    var changePercent: Double = 0
    var high: Double = 0
    var low: Double = 0
    var prevClose: Double = 0
    var tickDirection: Int = 0
    var isValid: Bool = false
}

final class GoldSnapshot {
    var quotes: [GoldQuote]
    var usdCnh: Double = 0
    var sourceName: String = ""
    var health: DataHealth = .connecting
    var updatedAt: Date = .distantPast
    var lastError: String = ""

    init() {
        var list: [GoldQuote] = []
        for inst in GoldInstrument.allCases {
            list.append(GoldQuote(instrument: inst))
        }
        quotes = list
    }

    func quote(_ inst: GoldInstrument) -> GoldQuote {
        return quotes[inst.rawValue]
    }

    func update(_ inst: GoldInstrument, _ q: GoldQuote) {
        quotes[inst.rawValue] = q
    }

    // 24h 人民币折算价：XAU/USD × USD/CNH ÷ 31.1034768（国内休市/夜盘也能看实时波动）
    func ensureConvertedQuote() {
        let xau = quote(.xauUsd)
        guard xau.isValid, usdCnh > 0 else { return }

        var conv = quote(.xauCnyGram)
        conv.price = ((xau.price * usdCnh / 31.1034768) * 100).rounded() / 100
        conv.isValid = conv.price > 0

        if xau.prevClose > 0 {
            let prevRmb = xau.prevClose * usdCnh / 31.1034768
            conv.prevClose = (prevRmb * 100).rounded() / 100
            conv.change = ((conv.price - conv.prevClose) * 100).rounded() / 100
            conv.changePercent = conv.prevClose > 0
                ? (((conv.price - conv.prevClose) / conv.prevClose * 100) * 100).rounded() / 100
                : 0
        } else {
            conv.changePercent = xau.changePercent
            conv.change = ((conv.price * xau.changePercent / 100) * 100).rounded() / 100
        }
        if xau.high > 0 { conv.high = ((xau.high * usdCnh / 31.1034768) * 100).rounded() / 100 }
        if xau.low > 0 { conv.low = ((xau.low * usdCnh / 31.1034768) * 100).rounded() / 100 }
        update(.xauCnyGram, conv)
    }
}

final class GoldDataService {
    static let eastmoneyURLString =
        "https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f14,f15,f16,f17,f18&secids=118.AU9999,118.AUTD,113.aum,122.XAU,101.GC00Y,133.USDCNH"
    static let sinaURLString =
        "https://hq.sinajs.cn/list=hf_XAU,hf_GC,gds_AU9999,gds_AUTD,nf_AU0,fx_susdcnh"
    static let goldApiURLString =
        "https://api.gold-api.com/price/XAU"

    private let session: URLSession
    private let lock = NSLock()
    private var lastSnapshot: GoldSnapshot?

    init() {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 8
        cfg.timeoutIntervalForResource = 20
        session = URLSession(configuration: cfg, delegate: RedirectBlocker(), delegateQueue: nil)
    }

    // 禁止自动重定向：重定向目标不经过我们的安全校验，因此一律不跟随（与 Windows 版 WinHTTP 行为一致）
    private final class RedirectBlocker: NSObject, URLSessionDataDelegate {
        func urlSession(
            _ session: URLSession,
            task: URLSessionTask,
            willPerformHTTPRedirection response: HTTPURLResponse,
            newRequest request: URLRequest,
            completionHandler: @escaping (URLRequest?) -> Void
        ) {
            completionHandler(nil)
        }
    }

    // MARK: - 数据抓取（主源东方财富 → 新浪财经 → Gold-API）

    func fetchEastmoney(_ completion: @escaping (GoldSnapshot?) -> Void) {
        httpGet(Self.eastmoneyURLString, referer: nil) { result in
            switch result {
            case .success(let data): completion(Self.parseEastmoney(data))
            case .failure: completion(nil)
            }
        }
    }

    func fetchSina(_ completion: @escaping (GoldSnapshot?) -> Void) {
        httpGet(Self.sinaURLString, referer: "https://finance.sina.com.cn/") { result in
            switch result {
            case .success(let data): completion(Self.parseSina(data))
            case .failure: completion(nil)
            }
        }
    }

    func fetchGoldApi(_ completion: @escaping (GoldSnapshot?) -> Void) {
        httpGet(Self.goldApiURLString, referer: nil) { result in
            switch result {
            case .success(let data): completion(Self.parseGoldApi(data))
            case .failure: completion(nil)
            }
        }
    }

    func fetchLatest(completion: @escaping (GoldSnapshot) -> Void) {
        fetchEastmoney { snap in
            if let snap = snap, Self.hasAnyValid(snap) {
                self.finish(snap, completion)
                return
            }
            self.fetchSina { snap2 in
                if let s = snap2, Self.hasAnyValid(s) {
                    self.finish(s, completion)
                    return
                }
                self.fetchGoldApi { snap3 in
                    if let s = snap3, Self.hasAnyValid(s) {
                        self.finish(s, completion)
                        return
                    }
                    self.finishOffline(completion)
                }
            }
        }
    }

    private func finish(_ snap: GoldSnapshot, _ completion: @escaping (GoldSnapshot) -> Void) {
        let out = commit(snap)
        completion(out)
    }

    private func finishOffline(_ completion: @escaping (GoldSnapshot) -> Void) {
        let offline = GoldSnapshot()
        lock.lock()
        let prev = lastSnapshot
        lock.unlock()
        if let prev = prev {
            for inst in GoldInstrument.allCases {
                var q = prev.quote(inst)
                q.tickDirection = 0
                offline.update(inst, q)
            }
            offline.usdCnh = prev.usdCnh
            offline.sourceName = prev.sourceName
            offline.updatedAt = prev.updatedAt
        }
        offline.health = .offline
        offline.lastError = "网络异常，正在重试..."
        completion(offline)
    }

    // 与 Windows 版一致：保留上一有效价、计算 tick 方向、先折算后回填
    private func commit(_ next: GoldSnapshot) -> GoldSnapshot {
        lock.lock()
        let prev = lastSnapshot
        lock.unlock()

        var n = next
        if let prev = prev, n.usdCnh <= 0, prev.usdCnh > 0 {
            n.usdCnh = prev.usdCnh
        }
        n.ensureConvertedQuote()

        if let prev = prev {
            for inst in GoldInstrument.allCases {
                var nq = n.quote(inst)
                let pq = prev.quote(inst)
                if !nq.isValid, pq.isValid {
                    nq = pq
                    nq.tickDirection = 0
                    n.update(inst, nq)
                } else if nq.isValid, pq.isValid {
                    if nq.price > pq.price + 0.0001 {
                        nq.tickDirection = 1
                    } else if nq.price < pq.price - 0.0001 {
                        nq.tickDirection = -1
                    } else {
                        nq.tickDirection = 0
                    }
                    n.update(inst, nq)
                }
            }
        }

        lock.lock()
        lastSnapshot = n
        lock.unlock()
        return n
    }

    private static func hasAnyValid(_ snap: GoldSnapshot) -> Bool {
        return snap.quotes.contains { $0.isValid }
    }

    // MARK: - HTTP + 安全校验（仅 http/https；拒绝环回/私有/保留地址；拒绝自动重定向）

    private func httpGet(
        _ urlString: String,
        referer: String?,
        completion: @escaping (Result<Data, String>) -> Void
    ) {
        let (ok, url, err) = validatePublicHttpURL(urlString)
        guard ok, let url = url else {
            completion(.failure(err))
            return
        }

        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        request.setValue("application/json, text/plain, */*", forHTTPHeaderField: "Accept")
        request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
        if let referer = referer {
            request.setValue(referer, forHTTPHeaderField: "Referer")
        }

        session.dataTask(with: request) { data, response, error in
            if let error = error {
                completion(.failure(error.localizedDescription))
                return
            }
            guard let http = response as? HTTPURLResponse else {
                completion(.failure("Non-HTTP response"))
                return
            }
            guard http.statusCode == 200 else {
                completion(.failure("HTTP status \(http.statusCode)"))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure("Empty response"))
                return
            }
            completion(.success(data))
        }.resume()
    }

    func validatePublicHttpURL(_ urlString: String) -> (ok: Bool, url: URL?, error: String) {
        if urlString.isEmpty {
            return (false, nil, "Empty URL")
        }
        guard let comps = URLComponents(string: urlString) else {
            return (false, nil, "Malformed URL")
        }
        guard let scheme = comps.scheme?.lowercased(), scheme == "http" || scheme == "https" else {
            return (false, nil, "Blocked non-HTTP scheme: \(comps.scheme ?? "none")")
        }
        if comps.user != nil || comps.password != nil {
            return (false, nil, "Userinfo disallowed")
        }
        guard let rawHost = comps.host, !rawHost.isEmpty else {
            return (false, nil, "Empty host")
        }
        let host = rawHost.lowercased()
        if isForbiddenHostName(host) {
            return (false, nil, "Blocked local or reserved hostname: \(host)")
        }
        let (publicHost, resolveErr) = resolvedHostIsPublic(host)
        if !publicHost {
            return (false, nil, resolveErr)
        }
        guard let url = comps.url else {
            return (false, nil, "URL construction failed")
        }
        return (true, url, "")
    }

    private static func isForbiddenHostName(_ host: String) -> Bool {
        if host == "localhost" || host == "localhost.localdomain" || host == "broadcasthost"
            || host == "ip6-localhost" || host == "ip6-loopback" {
            return true
        }
        if host.hasSuffix(".localhost") || host.hasSuffix(".local")
            || host.hasSuffix(".internal") || host.hasSuffix(".home.arpa") {
            return true
        }
        return false
    }

    // 发请求前用 getaddrinfo 实际解析 host，逐个地址校验（防止 DNS 名字指向内网/环回）
    private func resolvedHostIsPublic(_ host: String) -> (Bool, String) {
        var hints = addrinfo()
        hints.ai_socktype = SOCK_STREAM
        var result: UnsafeMutablePointer<addrinfo>? = nil
        let status = getaddrinfo(host, nil, &hints, &result)
        guard status == 0, let first = result else {
            return (false, "DNS resolution failed for host: \(host)")
        }
        defer { freeaddrinfo(result) }

        var addrCount = 0
        var cursor: UnsafeMutablePointer<addrinfo>? = first
        while let node = cursor {
            let info = node.pointee
            if let saPtr = info.ai_addr {
                if info.ai_family == AF_INET {
                    let blocked = saPtr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { sinPtr -> Bool in
                        let bytes = withUnsafeBytes(of: sinPtr.pointee.sin_addr) { raw -> [UInt8] in Array(raw) }
                        return GoldDataService.isBlockedIPv4(bytes)
                    }
                    addrCount += 1
                    if blocked {
                        return (false, "Blocked private/loopback/reserved IPv4: \(host)")
                    }
                } else if info.ai_family == AF_INET6 {
                    let blocked = saPtr.withMemoryRebound(to: sockaddr_in6.self, capacity: 1) { sin6Ptr -> Bool in
                        let bytes = withUnsafeBytes(of: sin6Ptr.pointee.sin6_addr) { raw -> [UInt8] in Array(raw) }
                        return GoldDataService.isBlockedIPv6(bytes)
                    }
                    addrCount += 1
                    if blocked {
                        return (false, "Blocked private/loopback/reserved IPv6 address")
                    }
                }
            }
            cursor = info.ai_next
        }
        if addrCount == 0 {
            return (false, "No IP addresses resolved for host: \(host)")
        }
        return (true, "")
    }

    static func isBlockedIPv4(_ b: [UInt8]) -> Bool {
        guard b.count == 4 else { return true }
        let a = b[0]
        let c = b[2]
        if a == 0 { return true }                                    // 0.0.0.0/8 unspecified
        if a == 10 { return true }                                   // 10.0.0.0/8 private
        if a == 100 && b[1] >= 64 && b[1] <= 127 { return true }      // 100.64.0.0/10 CGNAT
        if a == 127 { return true }                                  // loopback
        if a == 169 && b[1] == 254 { return true }                    // link-local / metadata
        if a == 172 && b[1] >= 16 && b[1] <= 31 { return true }      // 172.16.0.0/12 private
        if a == 192 && b[1] == 0 && c == 0 { return true }            // IETF assignments
        if a == 192 && b[1] == 0 && c == 2 { return true }            // TEST-NET-1
        if a == 192 && b[1] == 168 { return true }                    // 192.168.0.0/16 private
        if a == 198 && (b[1] == 18 || b[1] == 19) { return true }    // benchmarking
        if a == 198 && b[1] == 51 && c == 100 { return true }        // TEST-NET-2
        if a == 203 && b[1] == 0 && c == 113 { return true }         // TEST-NET-3
        if a >= 224 { return true }                                   // multicast / reserved
        return false
    }

    static func isBlockedIPv6(_ b: [UInt8]) -> Bool {
        guard b.count == 16 else { return true }
        let allZero = b.allSatisfy { $0 == 0 }
        if allZero { return true }                                    // ::
        var isLoopback = true
        for i in 0..<15 {
            if b[i] != 0 { isLoopback = false; break }
        }
        if isLoopback && b[15] == 1 { return true }                    // ::1
        var v4mapped = true
        for i in 0..<10 {
            if b[i] != 0 { v4mapped = false; break }
        }
        if v4mapped && b[10] == 0xFF && b[11] == 0xFF {
            return isBlockedIPv4(Array(b[12...15]))                    // ::ffff:0:0/96
        }
        if b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B {
            var midZero = true
            for i in 4..<12 {
                if b[i] != 0 { midZero = false; break }
            }
            if midZero { return isBlockedIPv4(Array(b[12...15])) }     // NAT64 64:ff9b::/96
        }
        if (b[0] & 0xFE) == 0xFC { return true }                       // fc00::/7 ULA
        if b[0] == 0xFE && ((b[1] & 0xC0) == 0x80 || (b[1] & 0xC0) == 0xC0) { return true } // link/site-local
        if b[0] == 0xFF { return true }                                // multicast
        if b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8 { return true } // 2001:db8::/32
        if b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0
            && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 { return true } // 100::/64 discard
        return false
    }

    // MARK: - 解析

    private static func num(_ entry: [String: Any], _ key: String) -> Double {
        guard let v = entry[key] else { return 0 }
        if let d = v as? Double { return d }
        if let i = v as? Int { return Double(i) }
        if let s = v as? String { return Double(s) ?? 0 }
        if let n = v as? NSNumber { return n.doubleValue }
        return 0
    }

    private static func mapEastmoneyCode(_ code: String) -> GoldInstrument? {
        switch code.lowercased() {
        case "au9999": return .au9999
        case "autd": return .auTd
        case "aum": return .shfeAu
        case "xau": return .xauUsd
        case "gc00y": return .comexGc
        default: return nil
        }
    }

    static func parseEastmoney(_ data: Data) -> GoldSnapshot? {
        guard let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let dataObj = obj["data"] as? [String: Any],
              let diff = dataObj["diff"] as? [[String: Any]] else { return nil }

        let snap = GoldSnapshot()
        snap.sourceName = "东方财富"
        snap.health = .live
        snap.updatedAt = Date()

        var valid = 0
        for entry in diff {
            guard let code = entry["f12"] as? String else { continue }
            let prev = num(entry, "f18")
            let hasPrev = prev > 0
            var last = num(entry, "f2")
            var pct = num(entry, "f3")
            var chg = num(entry, "f4")
            let high = num(entry, "f15")
            let low = num(entry, "f16")

            if last <= 0, hasPrev {
                last = prev
                pct = 0
                chg = 0
            }
            if last <= 0 { continue }

            if code.caseInsensitiveCompare("USDCNH") == .orderedSame {
                snap.usdCnh = last
                continue
            }
            guard let inst = mapEastmoneyCode(code) else { continue }

            var q = snap.quote(inst)
            q.price = last
            q.changePercent = pct
            if hasPrev {
                if chg == 0, last != prev {
                    chg = ((last - prev) * 100).rounded() / 100
                }
                q.change = chg
                q.prevClose = prev
            } else {
                q.change = chg
            }
            q.high = high
            q.low = low
            q.isValid = true
            snap.update(inst, q)
            valid += 1
        }

        return valid > 0 ? snap : nil
    }

    // 新浪返回 GBK 文本；本解析器只用其中 ASCII 数字字段，按 ISO Latin-1 解码保证永不失败
    static func parseSina(_ data: Data) -> GoldSnapshot? {
        guard let text = String(data: data, encoding: .isoLatin1) else { return nil }

        let snap = GoldSnapshot()
        snap.sourceName = "新浪财经"
        snap.health = .fallback
        snap.updatedAt = Date()

        var valid = 0
        for line in text.components(separatedBy: CharacterSet(charactersIn: "\r\n")) {
            guard let q1 = line.firstIndex(of: "\""), let q2 = line.lastIndex(of: "\""), q1 < q2 else { continue }
            let payload = String(line[line.index(after: q1)..<q2])
            let parts = payload.components(separatedBy: ",")

            if line.contains("hq_str_gds_AU9999"), parts.count >= 8 {
                var q = snap.quote(.au9999)
                if fillSinaStandard(&q, parts, last: 0, prev: 7, high: 4, low: 5) {
                    snap.update(.au9999, q); valid += 1
                }
            } else if line.contains("hq_str_gds_AUTD"), parts.count >= 8 {
                var q = snap.quote(.auTd)
                if fillSinaStandard(&q, parts, last: 0, prev: 7, high: 4, low: 5) {
                    snap.update(.auTd, q); valid += 1
                }
            } else if line.contains("hq_str_hf_XAU"), parts.count >= 8 {
                var q = snap.quote(.xauUsd)
                if fillSinaStandard(&q, parts, last: 0, prev: 7, high: 4, low: 5) {
                    snap.update(.xauUsd, q); valid += 1
                }
            } else if line.contains("hq_str_hf_GC"), parts.count >= 8 {
                var q = snap.quote(.comexGc)
                if fillSinaStandard(&q, parts, last: 0, prev: 7, high: 4, low: 5) {
                    snap.update(.comexGc, q); valid += 1
                }
            } else if line.contains("hq_str_nf_AU0"), parts.count >= 11 {
                var last = Double(parts[8]) ?? 0
                if last <= 0 { last = Double(parts[5]) ?? 0 }
                var prev = Double(parts[10]) ?? 0
                if prev <= 0 { prev = Double(parts[5]) ?? 0 }
                if last > 0 {
                    var q = snap.quote(.shfeAu)
                    q.price = (last * 100).rounded() / 100
                    q.prevClose = prev
                    q.high = Double(parts[3]) ?? 0
                    q.low = Double(parts[4]) ?? 0
                    if prev > 0 {
                        q.change = ((q.price - prev) * 100).rounded() / 100
                        q.changePercent = (((q.price - prev) / prev * 100) * 100).rounded() / 100
                    }
                    q.isValid = true
                    snap.update(.shfeAu, q)
                    valid += 1
                }
            } else if line.contains("hq_str_fx_susdcnh"), parts.count >= 9 {
                var fx = Double(parts[8]) ?? 0
                if fx <= 0 { fx = Double(parts[1]) ?? 0 }
                if fx > 0 { snap.usdCnh = fx }
            }
        }

        return valid > 0 ? snap : nil
    }

    private static func fillSinaStandard(
        _ q: inout GoldQuote,
        _ parts: [String],
        last: Int, prev: Int, high: Int, low: Int
    ) -> Bool {
        guard parts.count > max(last, prev, high, low) else { return false }
        var lastVal = Double(parts[last]) ?? 0
        let prevVal = Double(parts[prev]) ?? 0
        if lastVal <= 0, prevVal > 0 { lastVal = prevVal }
        guard lastVal > 0 else { return false }

        q.price = (lastVal * 100).rounded() / 100
        q.prevClose = prevVal
        q.high = Double(parts[high]) ?? 0
        q.low = Double(parts[low]) ?? 0
        if prevVal > 0 {
            q.change = ((q.price - prevVal) * 100).rounded() / 100
            q.changePercent = (((q.price - prevVal) / prevVal * 100) * 100).rounded() / 100
        }
        q.isValid = true
        return true
    }

    static func parseGoldApi(_ data: Data) -> GoldSnapshot? {
        guard let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let price = (obj["price"] as? NSNumber)?.doubleValue, price > 0 else { return nil }

        let snap = GoldSnapshot()
        snap.sourceName = "Gold-API"
        snap.health = .fallback
        snap.updatedAt = Date()

        var q = snap.quote(.xauUsd)
        q.price = (price * 100).rounded() / 100
        q.isValid = true
        snap.update(.xauUsd, q)
        return snap
    }
}
