package local.deskbridge.mobile

import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.InetAddress
import java.net.Socket

internal class Invitation(val endpoint: Pairing,val mobilePort: Int,val expires: Long){
    companion object {
        fun parse(text: String,identity: String,now: Long=System.currentTimeMillis()/1000): Invitation {
            require(text.length in 1..384)
            val parts=text.split('|')
            require(parts.size==6&&parts[0]=="DeskBridge-Join/1")
            val octets=parts[1].split('.')
            require(octets.size==4&&octets.all{it.toIntOrNull() in 0..255 && it.toInt().toString()==it})
            val address=InetAddress.getByAddress(octets.map{it.toInt().toByte()}.toByteArray())
            require(Wire.privateAddress(address)&&!address.isLoopbackAddress)
            val deadline=parts[4].toLong()
            require(deadline>now && deadline<=now+150)
            val endpoint=Pairing(parts[1],parts[2].toInt(),parts[5],identity)
            endpoint.validate()
            val port=parts[3].toInt()
            require(port in 1024..65535 && port!=endpoint.port)
            return Invitation(endpoint,port,deadline)
        }
    }
    fun enroll(onSocket:(Socket)->Unit):Pairing=Wire.connect(endpoint,onSocket).use { socket->
        val remaining=expires*1000-System.currentTimeMillis()
        require(remaining in 1..150000)
        socket.soTimeout=remaining.toInt()
        Wire.write(DataOutputStream(socket.outputStream),JSONObject().put("Kind","enroll-mobile").put("Id",endpoint.identity))
        val reply=Wire.read(DataInputStream(socket.inputStream))
        require(reply.getString("Kind")=="enrolled-mobile"&&reply.getString("Id")==endpoint.identity&&reply.getInt("Code")==mobilePort)
        val code=reply.getString("Text")
        require(Pairing.parse(code).second==Pairing.parse(endpoint.code).second&&code!=endpoint.code)
        Pairing(endpoint.host,mobilePort,code,endpoint.identity)
    }
}
