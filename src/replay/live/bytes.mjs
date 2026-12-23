// 只实现业务解析器所需的字节读取。浏览器的 latin1 解码按 Windows-1252 映射，
// 与逐字节映射不同，故 latin1 与 ascii 在这里按字节转换。
const utf8 = new TextDecoder('utf-8', { ignoreBOM: true })

export class Bytes extends Uint8Array {
  #view = new DataView(this.buffer, this.byteOffset, this.byteLength)

  readInt8(i) { return this.#view.getInt8(i) }
  readInt16BE(i) { return this.#view.getInt16(i) }
  readUInt16BE(i) { return this.#view.getUint16(i) }
  readInt32BE(i) { return this.#view.getInt32(i) }
  readUInt32BE(i) { return this.#view.getUint32(i) }

  toString(encoding, start = 0, end = this.length) {
    if (encoding === 'utf8') return utf8.decode(this.subarray(start, end))
    const mask = encoding === 'ascii' ? 127 : 255
    let text = ''
    for (let i = start; i < Math.min(this.length, end); i++) text += String.fromCharCode(this[i] & mask)
    return text
  }

  findKey(key, start = 0) {
    const first = key.charCodeAt(0)
    for (let i = this.indexOf(first, start); i >= 0; i = this.indexOf(first, i + 1)) {
      let j = 1
      while (j < key.length && this[i + j] === key.charCodeAt(j)) j++
      if (j === key.length) return i
    }
    return -1
  }

  static decode(text) {
    if (typeof text !== 'string') throw Error()
    const raw = atob(text)
    if (btoa(raw) !== text) throw Error()
    const bytes = new Bytes(raw.length)
    for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i)
    return bytes
  }

  static concat(parts) {
    const result = new Bytes(parts.reduce((sum, p) => sum + p.length, 0))
    let offset = 0
    for (const part of parts) {
      result.set(part, offset)
      offset += part.length
    }
    return result
  }
}
