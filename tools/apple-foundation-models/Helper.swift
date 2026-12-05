// Optional macOS 27+ component. The managed worker owns dispatch, timeout and settlement.
import Darwin
import Foundation
import FoundationModels

private let modelID = "system-language-model-general"
private enum Failure: Error { case invalid }

private func buildID() throws -> String {
    var size = 0
    guard sysctlbyname("kern.osversion", nil, &size, nil, 0) == 0, (1...64).contains(size)
    else { throw Failure.invalid }
    var bytes = [CChar](repeating: 0, count: size)
    guard sysctlbyname("kern.osversion", &bytes, &size, nil, 0) == 0 else { throw Failure.invalid }
    return bytes.withUnsafeBufferPointer { String(cString: $0.baseAddress!) }
}

private struct Request: Decodable {
    let version: Int
    let model, osBuild, variant, requestID, prompt: String
}

private struct Receipt: Encodable {
    let version = 1
    let model = modelID
    let osBuild, variant, requestID, text: String
    let inputTokens, cachedInputTokens, outputTokens, reasoningTokens: Int
}

private func readExactly(_ count: Int) throws -> Data {
    var buffer = Data()
    while buffer.count < count {
        guard let part = try FileHandle.standardInput.read(upToCount: count - buffer.count), !part.isEmpty
        else { throw Failure.invalid }
        buffer.append(part)
    }
    return buffer
}

@main
private enum Helper {
    static func main() async {
        do {
            let build = try buildID()
            let model = SystemLanguageModel.default
            let variant: String
            switch model.variant {
            case .core3: variant = "core3"
            case .coreAdvanced3: variant = "coreAdvanced3"
            default: variant = "unknown"
            }
            if CommandLine.arguments.dropFirst() == ["--availability"] {
                print("system-language-model-general \(build) \(variant) " + (model.isAvailable ? "available" : "unavailable"))
                return
            }
            guard CommandLine.arguments.count == 1 else { throw Failure.invalid }
            // Parent loss also closes stdin. The process deadline survives a dead worker.
            alarm(35)
            let length = try readExactly(4).reduce(0) { ($0 << 8) | Int($1) }
            guard (1...32768).contains(length) else { throw Failure.invalid }
            let request = try JSONDecoder().decode(Request.self, from: readExactly(length))
            guard request.version == 1, request.model == modelID, request.osBuild == build,
                  variant != "unknown", request.variant == variant,
                  UUID(uuidString: request.requestID) != nil, (1...4096).contains(request.prompt.utf8.count),
                  model.isAvailable else { throw Failure.invalid }
            let work = Task {
                guard try await model.tokenCount(for: request.prompt) <= 2048 else { throw Failure.invalid }
                try Task.checkCancellation()
                let session = LanguageModelSession(model: model, tools: [])
                let options = GenerationOptions(samplingMode: .greedy, maximumResponseTokens: 512,
                                                toolCallingMode: .disallowed)
                let response = try await session.respond(to: request.prompt, options: options, contextOptions: .init())
                try Task.checkCancellation()
                guard response.content.utf8.count <= 16384 else { throw Failure.invalid }
                let usage = response.usage
                let receipt = Receipt(osBuild: build, variant: variant, requestID: request.requestID, text: response.content,
                                      inputTokens: usage.input.totalTokenCount, cachedInputTokens: usage.input.cachedTokenCount,
                                      outputTokens: usage.output.totalTokenCount, reasoningTokens: usage.output.reasoningTokenCount)
                try FileHandle.standardOutput.write(contentsOf: JSONEncoder().encode(receipt))
            }
            DispatchQueue.global().async {
                // A control byte or EOF requests cooperative cancellation. No second turn is accepted.
                _ = try? FileHandle.standardInput.read(upToCount: 1)
                work.cancel()
            }
            try await work.value
        } catch {
            // Raw model errors and prompts never enter logs.
            exit(1)
        }
    }
}
