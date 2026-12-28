import Foundation
import NaturalLanguage

let texts = try JSONDecoder().decode([String].self, from: FileHandle.standardInput.readDataToEndOfFile())
guard let encoder = NLEmbedding.sentenceEmbedding(for: .english) else {
    fatalError("English sentence embeddings are unavailable")
}
let vectors = texts.map { text -> [Float] in
    guard let vector = encoder.vector(for: text) else { fatalError("Missing sentence embedding") }
    return vector.map { Float($0) }
}
let result: [String: Any] = ["Model":"NaturalLanguage.en.\(encoder.revision)", "Vectors":vectors]
FileHandle.standardOutput.write(try JSONSerialization.data(withJSONObject: result))
