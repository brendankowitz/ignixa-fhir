// Reads `SqlOnFhirViewRowsVerifier --cases` and compares the oracle's rows with those of the sql-on-fhir.js runner.
import { createInterface } from 'node:readline'
import { evaluate } from './index.js'

const canonical = (rows) =>
  rows.map((row) => Object.entries(row).map(([name, value]) => `${name}=${value}`).sort().join(' ')).sort()

let resources
let views = 0
let same = 0
let different = 0
let first
for await (const line of createInterface({ input: process.stdin })) {
  if (!resources) {
    resources = JSON.parse(line)
    continue
  }
  const { view, expected } = JSON.parse(line)
  views++
  resources.forEach((resource, index) => {
    let actual
    try {
      actual = canonical(evaluate(view, [resource]))
    } catch (error) {
      // Every view in the bound is valid, so a runner error says nothing about the oracle: no answer.
      console.error(`The reference runner failed on ${JSON.stringify({ view, resource })}`)
      throw error
    }
    if (JSON.stringify(actual) === JSON.stringify(expected[index])) {
      same++
      return
    }
    different++
    first ??= { view, resource, actual, expected: expected[index] }
  })
}
console.log(`${views} views, ${same} checks agree`)
if (different > 0) console.log(`DIFFERENT ${different}\n${JSON.stringify(first)}`)
// Node exits 1 on an uncaught error, a failed import or evaluation included, so a difference exits 3.
process.exitCode = views === 0 ? 2 : different === 0 ? 0 : 3
