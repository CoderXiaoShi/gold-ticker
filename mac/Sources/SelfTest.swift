import Foundation

func runSelfTest() -> Int32 {
    var failures: Int32 = 0
    let service = GoldDataService()

    print("=== 1. URL / Host Security Validation Tests ===")
    let blocked = [
        "http://localhost/test",
        "http://127.0.0.1/test",
        "http://[::1]/test",
        "http://10.0.0.1/test",
        "http://172.16.0.1/test",
        "http://192.168.1.1/test",
        "http://169.254.169.254/latest/meta-data/",
        "file:///C:/Windows/win.ini",
        "ftp://example.com/file"
    ]
    for url in blocked {
        let (ok, _, err) = service.validatePublicHttpURL(url)
        if ok {
            print("FAIL (should block): \(url)")
            failures += 1
        } else {
            print("PASS blocked: \(url) -> \(err)")
        }
    }

    print("=== 2. Primary Source (Eastmoney) Live Fetch ===")
    let em = awaitSnapshot { done in service.fetchEastmoney(done) }
    if let snap = em, snap.quote(.au9999).isValid, snap.quote(.xauUsd).isValid {
        printSnapshot(snap)
    } else {
        print("FAIL: Eastmoney fetch returned incomplete data")
        failures += 1
    }

    print("=== 3. Fallback 1 (Sina) Live Fetch ===")
    let sina = awaitSnapshot { done in service.fetchSina(done) }
    if let snap = sina, snap.quote(.au9999).isValid, snap.quote(.xauUsd).isValid {
        printSnapshot(snap)
    } else {
        print("FAIL: Sina fetch returned incomplete data")
        failures += 1
    }

    print("=== 4. Unified FetchLatest (with XAU->CNY/g conversion) ===")
    let sem = DispatchSemaphore(value: 0)
    var latest: GoldSnapshot?
    service.fetchLatest { snap in
        latest = snap
        sem.signal()
    }
    sem.wait()
    if let snap = latest, snap.health != .offline, snap.quote(.xauCnyGram).isValid {
        printSnapshot(snap)
    } else {
        print("FAIL: Unified FetchLatest failed")
        failures += 1
    }

    if failures == 0 {
        print("ALL SELF-TESTS PASSED")
    } else {
        print("SELF-TEST FAILURES: \(failures)")
    }
    return failures
}

private func awaitSnapshot(_ call: (@escaping (GoldSnapshot?) -> Void) -> Void) -> GoldSnapshot? {
    let sem = DispatchSemaphore(value: 0)
    var out: GoldSnapshot?
    call { snap in
        out = snap
        sem.signal()
    }
    sem.wait()
    return out
}

private func printSnapshot(_ snap: GoldSnapshot) {
    print(String(format: "Source=%@ Health=%d USD/CNH=%.4f", snap.sourceName, snap.health.rawValue, snap.usdCnh))
    for inst in GoldInstrument.allCases {
        let q = snap.quote(inst)
        if q.isValid {
            print(String(
                format: "  [%d] %@: %.2f (%+.2f, %+.2f%%)",
                inst.rawValue,
                inst.shortLabel,
                q.price,
                q.change,
                q.changePercent))
        }
    }
}
