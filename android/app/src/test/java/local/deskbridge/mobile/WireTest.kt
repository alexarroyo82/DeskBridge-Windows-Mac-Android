package local.deskbridge.mobile

import org.junit.Assert.*
import org.junit.Test
import org.json.JSONObject
import java.io.*
import java.net.InetAddress

class WireTest {
    @Test fun unicodeFrameRoundtrip(){val bytes=ByteArrayOutputStream();Wire.write(DataOutputStream(bytes),JSONObject().put("Kind","mobile-text").put("Text","日本語😀\n"));assertEquals("日本語😀\n",Wire.read(DataInputStream(ByteArrayInputStream(bytes.toByteArray()))).getString("Text"))}
    @Test(expected=IllegalArgumentException::class) fun hugeFrameRejected(){Wire.read(DataInputStream(ByteArrayInputStream(byteArrayOf(127,127,127,127))))}
    @Test(expected=EOFException::class) fun truncatedFrameRejected(){Wire.read(DataInputStream(ByteArrayInputStream(byteArrayOf(0,0,0,20,1))))}
    @Test fun privateLANFilter(){for(ip in listOf("192.168.1.2","10.0.0.2","172.16.0.2","127.0.0.1"))assertTrue(Wire.privateAddress(InetAddress.getByName(ip)));for(ip in listOf("8.8.8.8","172.32.0.1","0.0.0.0","::1"))assertFalse(Wire.privateAddress(InetAddress.getByName(ip)))}
    @Test(expected=IllegalArgumentException::class) fun wrongPairingRejected(){Pairing.parse("DB1.bad.key")}
    @Test fun independentProofRoles(){val secret=ByteArray(32){42};val nonce="A".repeat(64);assertNotEquals(Wire.proof(secret,"host",nonce),Wire.proof(secret,"client",nonce));assertEquals(64,Wire.proof(secret,"client",nonce).length)}
    @Test fun pairingMetadataValidated(){val code="DB1."+"A".repeat(64)+"."+"B".repeat(64);Pairing("desktop.local",24873,code,"01234567-89ab-cdef-0123-456789abcdef").validate()}
    @Test fun existingDotNetAndMacProtocolVectorsAgree(){val j=JSONObject(javaClass.classLoader!!.getResourceAsStream("ProtocolVectors.json")!!.bufferedReader().readText());val secret=j.getString("SecretHex").chunked(2).map{it.toInt(16).toByte()}.toByteArray();assertEquals(j.getString("ClientProof"),Wire.proof(secret,"client",j.getString("Nonce")));assertEquals(j.getString("HostProof"),Wire.proof(secret,"host",j.getString("Nonce")));val frame=java.util.Base64.getDecoder().decode(j.getString("FrameBase64"));assertEquals(j.getString("Text"),Wire.read(DataInputStream(ByteArrayInputStream(frame))).getString("Text"));assertEquals(j.getString("PngHash"),Wire.digest(java.util.Base64.getDecoder().decode(j.getString("PngBase64"))))}
}
