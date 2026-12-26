// Run under the selected Mac SDK. Reuse the existing DeskBridge artwork.
import AppKit
let destination = URL(fileURLWithPath: CommandLine.arguments[2])
guard let mark = NSImage(contentsOfFile: CommandLine.arguments[1]) else { fatalError("Missing icon") }
func draw(_ name: String, _ width: Int, _ height: Int, paint: (NSRect) -> Void) throws {
    guard let pixels = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: width, pixelsHigh: height,
        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
        bytesPerRow: 0, bitsPerPixel: 0), let context = NSGraphicsContext(bitmapImageRep: pixels)
    else { fatalError("Artwork context") }
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = context
    context.imageInterpolation = .high
    let rect = NSRect(x: 0, y: 0, width: CGFloat(width), height: CGFloat(height))
    NSColor.clear.setFill(); rect.fill(using: .copy)
    paint(rect)
    NSGraphicsContext.restoreGraphicsState()
    guard let data = pixels.representation(using: .png, properties: [:]) else { fatalError("PNG") }
    try data.write(to: destination.appendingPathComponent(name), options: .withoutOverwriting)
}
for size in [16,32,128,256,512] {
    for factor in [1,2] {
        let suffix = factor == 1 ? "" : "@2x"
        try draw("DeskBridge.iconset/icon_\(size)x\(size)\(suffix).png",size*factor,size*factor) { mark.draw(in: $0) }
    }
}
try draw("install.png",600,360) { rect in
    NSGradient(starting:NSColor(calibratedWhite:0.99,alpha:1),
        ending:NSColor(calibratedRed:0.87,green:0.93,blue:0.99,alpha:1))!.draw(in:rect,angle:-90)
    func center(_ text:String,_ y:CGFloat,_ size:CGFloat,_ weight:NSFont.Weight) {
        let attr:[NSAttributedString.Key:Any] = [.font:NSFont.systemFont(ofSize:size,weight:weight),
            .foregroundColor:NSColor(calibratedRed:0.09,green:0.21,blue:0.36,alpha:1)]
        let label=text as NSString
        label.draw(at:NSPoint(x:(600-label.size(withAttributes:attr).width)/2,y:y),withAttributes:attr)
    }
    center("DeskBridge",290,29,.semibold)
    center("Drag DeskBridge Mac into Applications",260,16,.regular)
    center("→",141,46,.medium)
    center("Apple silicon   ·   macOS 14 or later",24,13,.regular)
}
