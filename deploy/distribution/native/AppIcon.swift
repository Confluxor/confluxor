import AppKit

// Draws the Confluxor app icon set at packaging time: the light symbol on a navy rounded square.
// Usage: app-icon SYMBOL_SVG ICONSET_DIRECTORY
MainActor.assumeIsolated {
    let arguments = CommandLine.arguments
    guard arguments.count == 3, let mark = NSImage(contentsOf: URL(fileURLWithPath: arguments[1])) else { exit(2) }
    let folder = URL(fileURLWithPath: arguments[2], isDirectory: true)
    for points in [16, 32, 128, 256, 512] {
        for scale in [1, 2] {
            let size = points * scale
            guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size,
                      bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                      colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0),
                  let context = NSGraphicsContext(bitmapImageRep: bitmap)
            else { exit(2) }
            NSGraphicsContext.current = context
            let unit = CGFloat(size) / 512
            NSColor(srgbRed: 17 / 255, green: 26 / 255, blue: 48 / 255, alpha: 1).setFill()
            NSBezierPath(roundedRect: NSRect(x: 40 * unit, y: 40 * unit, width: 432 * unit, height: 432 * unit),
                         xRadius: 96 * unit, yRadius: 96 * unit).fill()
            mark.draw(in: NSRect(x: 112 * unit, y: 112 * unit, width: 288 * unit, height: 288 * unit))
            context.flushGraphics()
            let name = scale == 1 ? "icon_\(points)x\(points).png" : "icon_\(points)x\(points)@2x.png"
            guard let png = bitmap.representation(using: .png, properties: [:]),
                  (try? png.write(to: folder.appendingPathComponent(name))) != nil
            else { exit(2) }
        }
    }
}
