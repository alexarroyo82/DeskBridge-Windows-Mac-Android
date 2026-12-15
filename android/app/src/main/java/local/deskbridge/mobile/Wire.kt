package local.deskbridge.mobile

import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.UUID
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

data class Pairing(val host: String, val port: Int, val code: String, val identity: String) {
    fun validate() {
        require(host.isNotBlank() && host.length <= 253 && host.none { it.isWhitespace() }) { "Enter a Host hostname or private IPv4 address" }
        require(port in 1024..65535) { "Port must be 1024–65535" }
        parse(code); UUID.fromString(identity)
    }
    companion object {
        fun parse(code: String): Pair<ByteArray,String> {
            val a=code.trim().split('.')
            require(a.size==3 && a[0]=="DB1" && a[1].matches(Regex("[0-9a-fA-F]{64}")) && a[2].matches(Regex("[0-9a-fA-F]{64}"))) { "Paste the complete Mobile pairing code from the Host" }
            return a[1].chunked(2).map { it.toInt(16).toByte() }.toByteArray() to a[2].uppercase()
        }
    }
}
object Wire {
    const val MAX=8192
    fun hex(bytes: ByteArray)=bytes.joinToString("") { "%02X".format(it.toInt() and 255) }
    fun digest(bytes: ByteArray)=hex(MessageDigest.getInstance("SHA-256").digest(bytes))
    fun proof(secret: ByteArray,role: String,nonce: String): String {
        val h=Mac.getInstance("HmacSHA256");h.init(SecretKeySpec(secret,"HmacSHA256"))
        return hex(h.doFinal("DeskBridge/1/$role/$nonce".toByteArray(Charsets.UTF_8)))
    }
    fun privateAddress(a: InetAddress): Boolean {
        if(a !is Inet4Address)return false
        val b=a.address.map { it.toInt() and 255 }
        return b[0]==127 || b[0]==10 || b[0]==192&&b[1]==168 || b[0]==172&&b[1] in 16..31 || b[0]==169&&b[1]==254
    }
    fun read(input: DataInputStream,max: Int=MAX): JSONObject {
        val size=input.readInt();require(size in 1..max) { "Invalid Host frame size" }
        val bytes=ByteArray(size);input.readFully(bytes);return JSONObject(String(bytes,Charsets.UTF_8))
    }
    fun write(output: DataOutputStream,p: JSONObject,max: Int=MAX) {
        val bytes=p.toString().toByteArray(Charsets.UTF_8);require(bytes.size in 1..max)
        output.writeInt(bytes.size);output.write(bytes);output.flush()
    }
    fun connect(pair: Pairing,onSocket: (Socket)->Unit): SSLSocket {
        pair.validate();val (secret,pin)=Pairing.parse(pair.code)
        val address=InetAddress.getAllByName(pair.host).firstOrNull { privateAddress(it) } ?: error("Host must resolve to a private IPv4 LAN address")
        val raw=Socket();try{onSocket(raw);raw.tcpNoDelay=true;raw.connect(InetSocketAddress(address,pair.port),3000);raw.soTimeout=3000
        val trust=object:X509TrustManager {
            override fun getAcceptedIssuers()=emptyArray<X509Certificate>()
            override fun checkClientTrusted(chain: Array<X509Certificate>,authType: String) { error("Not a server") }
            override fun checkServerTrusted(chain: Array<X509Certificate>,authType: String) {
                require(chain.isNotEmpty()&&MessageDigest.isEqual(digest(chain[0].encoded).toByteArray(),pin.toByteArray())) { "Host certificate changed; pairing required" };chain[0].checkValidity()
            }
        }
            val context=SSLContext.getInstance("TLS");context.init(null,arrayOf<TrustManager>(trust),SecureRandom())
            val socket=context.socketFactory.createSocket(raw,"DeskBridge",pair.port,true) as SSLSocket;onSocket(socket)
            socket.enabledProtocols=arrayOf("TLSv1.3","TLSv1.2");socket.startHandshake()
            val input=DataInputStream(socket.inputStream);val output=DataOutputStream(socket.outputStream)
            val challenge=read(input);val nonce=challenge.optString("Text")
            require(challenge.optString("Kind")=="challenge"&&nonce.matches(Regex("[A-Fa-f0-9]{64}"))) { "Invalid Host challenge" }
            val clientNonce=hex(ByteArray(32).also { SecureRandom().nextBytes(it) })
            write(output,JSONObject().put("Kind","proof").put("Text",proof(secret,"client",nonce)).put("Id",clientNonce))
            val ack=read(input)
            require(ack.optString("Kind")=="authenticated"&&MessageDigest.isEqual(ack.optString("Text").toByteArray(),proof(secret,"host",clientNonce).toByteArray())) { "Mobile pairing was rejected" }
            socket.soTimeout=2000;return socket
        }catch(e: Exception){raw.close();throw e}
    }
}
