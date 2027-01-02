// Reads `SqlOnFhirViewRowsVerifier --cases` and compares the oracle's rows with those of the sql-on-fhir.js runner.
import { createInterface } from 'node:readline'
import { evaluate } from './index.js'

const canonical = (rows) =>
  rows.map((row) => Object.entries(row).map(([name, value]) => `${name}=${value}`).sort().join(' ')).sort()

let resources
let views = 0
let same = 0
const different = new Map()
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
      actual = [`error: ${error.message}`]
    }
    if (JSON.stringify(actual) === JSON.stringify(expected[index])) {
      same++
      return
    }
    const kind = actual[0]?.startsWith('error: ') ? actual[0].split(/[:[\n]/, 2).join(':') : 'other rows'
    const seen = different.get(kind)
    different.set(kind, { count: (seen?.count ?? 0) + 1, first: seen?.first ?? { view, resource, actual, expected: expected[index] } })
  })
}
console.log(`${views} views, ${same} checks agree`)
for (const [kind, { count, first }] of different) console.log(`DIFFERENT ${count} ${kind}\n${JSON.stringify(first)}`)
// Node exits 1 on an uncaught error, a failed import included, so a difference exits 3.
process.exitCode = views === 0 ? 2 : different.size === 0 ? 0 : 3
