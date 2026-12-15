import AppKit
import CoreGraphics
import Carbon
import Darwin

// Per-process, per-user gate. No shared files, helpers, account enumeration or
// private lock-screen notifications. Workspace notifications drive transitions;
// documented Quartz state is rechecked at each native operation.
enum MacSession {
    static func eligible(workspace: Bool, sleeping: Bool, configuring: Bool, console: Bool) -> Bool { workspace && !sleeping && !configuring && console }
    static var workspaceActive = true
    static var sleeping = false
    static var configuring = false
    // These public Quartz/Carbon checks do not access AppKit or mutable UI state.
    static var consoleUserReady: Bool {
        guard let info = CGSessionCopyCurrentDictionary() as? [String: Any],
              info[kCGSessionOnConsoleKey as String] as? Bool == true,
              info[kCGSessionLoginDoneKey as String] as? Bool == true,
              let user = info[kCGSessionUserIDKey as String] as? NSNumber,
              user.uint32Value == getuid(), !IsSecureEventInputEnabled() else { return false }
        return true
    }
    static var consoleReady: Bool {
        guard consoleUserReady, let app = NSWorkspace.shared.frontmostApplication,
              let bundle = app.bundleIdentifier, bundle != "com.apple.loginwindow" else { return false }
        return true
    }
    static var available: Bool { eligible(workspace: workspaceActive, sleeping: sleeping, configuring: configuring, console: consoleReady) }
    static func require() throws { guard available else { throw WireError("Mac session is inactive, locked or protected") } }
}
