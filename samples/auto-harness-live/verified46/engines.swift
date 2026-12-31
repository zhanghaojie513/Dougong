import Foundation
import JavaScriptCore
// No candidate code enters this process. Accept only trusted standard API probes.
let program = String(data:FileHandle.standardInput.readDataToEndOfFile(), encoding:.utf8)!
let ctx = JSContext()!
guard let output = ctx.evaluateScript(program), output.isString else {exit(1)}
print(output.toString()!)
