typealias BackupProgressHandler = @Sendable (Double) -> Void

/// The serial backup worker reports all planned drawings on the same scale.
final class BackupProgress {
    private let total: Double
    private let report: BackupProgressHandler
    private var processed: Double = 0

    init(drawings: Int, report: @escaping BackupProgressHandler) {
        total = Double(drawings) + 1 // Publishing the snapshot is the final unit.
        self.report = report
        report(0)
    }

    func finishDrawings(_ count: Int = 1) {
        guard count > 0 else { return }
        processed += Double(count)
        report(min(processed / total, 1))
    }

    func reportBytes(written: Int64, totalBytes: Int64) {
        guard totalBytes > 0 else { return }
        let fraction = Double(min(written, totalBytes)) / Double(totalBytes)
        report(min((processed + fraction) / total, 1))
    }

    func finishBackup() {
        report(1)
    }
}
