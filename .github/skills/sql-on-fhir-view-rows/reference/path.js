// Stands in for sql-on-fhir.js src/path.js, which needs the fhirpath package. The bound uses only these four paths.
export function fhirpath_evaluate(node, path, constants, envVars) {
  if (path === '%rowIndex') return [envVars.rowIndex]
  if (!['id', 'item', 'code'].includes(path)) throw new Error(`No stand-in for path ${path}`)
  return node[path] === undefined ? [] : [node[path]].flat()
}
