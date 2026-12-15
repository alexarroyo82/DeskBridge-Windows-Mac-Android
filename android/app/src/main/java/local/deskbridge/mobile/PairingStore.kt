package local.deskbridge.mobile

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import org.json.JSONObject
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

interface PairingPersistence {
    fun load(): Pairing?
    fun save(host: String,port: Int,code: String,identity: String): Pairing
}
class PairingStore(context: Context):PairingPersistence {
    private val file=AtomicFile(java.io.File(context.noBackupFilesDir,"mobile-pairing.enc"))
    internal fun hasStoredPairing()=file.baseFile.exists()||java.io.File(file.baseFile.path+".bak").exists()
    private val alias="deskbridge.mobile.pairing.v1"
    private fun key(): SecretKey {
        val store=KeyStore.getInstance("AndroidKeyStore");store.load(null)
        (store.getKey(alias,null) as? SecretKey)?.let { return it }
        val generator=KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES,"AndroidKeyStore")
        generator.init(KeyGenParameterSpec.Builder(alias,KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT).setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setUnlockedDeviceRequired(true).build())
        return generator.generateKey()
    }
    override fun load(): Pairing? {
        if(!file.baseFile.exists())return null
        val all=file.readFully();require(all.size in 29..8192)
        val cipher=Cipher.getInstance("AES/GCM/NoPadding");cipher.init(Cipher.DECRYPT_MODE,key(),GCMParameterSpec(128,all.copyOfRange(0,12)))
        val j=JSONObject(String(cipher.doFinal(all.copyOfRange(12,all.size)),Charsets.UTF_8))
        return Pairing(j.getString("host"),j.getInt("port"),j.getString("code"),j.getString("identity")).also { it.validate() }
    }
    override fun save(host: String,port: Int,code: String,identity: String): Pairing {
        val pair=Pairing(host.trim(),port,code.trim(),identity);pair.validate()
        val j=JSONObject().put("host",pair.host).put("port",pair.port).put("code",pair.code).put("identity",pair.identity)
        val cipher=Cipher.getInstance("AES/GCM/NoPadding");cipher.init(Cipher.ENCRYPT_MODE,key())
        val out=file.startWrite()
        try { out.write(cipher.iv+cipher.doFinal(j.toString().toByteArray(Charsets.UTF_8)));file.finishWrite(out) }catch(e: Exception){file.failWrite(out);throw e}
        return pair
    }
    fun forget(){file.delete()}
}
