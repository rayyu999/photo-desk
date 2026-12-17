import AppKit

let arguments = CommandLine.arguments
if arguments.contains("--self-test") {
    exit(runSelfTest() ? 0 : 1)
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
