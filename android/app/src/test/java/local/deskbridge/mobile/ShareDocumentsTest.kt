package local.deskbridge.mobile

import android.content.ClipData
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class ShareDocumentsTest {
    private val photo=Uri.parse("content://fixture/screen.png")
    private val doc=Uri.parse("content://fixture/document.pdf")
    private val ctx=object:ContextWrapper(RuntimeEnvironment.getApplication()){
        override fun checkUriPermission(uri:Uri,pid:Int,uid:Int,modeFlags:Int)=
            if(uri==doc||uri==photo)PackageManager.PERMISSION_GRANTED else PackageManager.PERMISSION_DENIED
    }
    @Test fun singleAndClipOnlyMultiple(){
        val share=Intent(Intent.ACTION_SEND).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        share.putExtra(Intent.EXTRA_STREAM,photo)
        assertEquals(listOf(photo),ctx.sharedDocuments(share))
        val many=Intent(Intent.ACTION_SEND_MULTIPLE).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        many.clipData=ClipData.newRawUri("documents",photo).apply{
            addItem(ClipData.Item(doc));addItem(ClipData.Item(photo))
        }
        assertEquals(listOf(photo,doc),ctx.sharedDocuments(many))
    }
    @Test fun unauthorizedSharesProduceNoSelection(){
        val request=Intent(Intent.ACTION_SEND).putExtra(Intent.EXTRA_STREAM,photo)
        assertTrue(ctx.sharedDocuments(request).isEmpty())
        request.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        request.putExtra(Intent.EXTRA_STREAM,Uri.parse("content://fixture/private"))
        assertTrue(ctx.sharedDocuments(request).isEmpty())
        request.putExtra(Intent.EXTRA_STREAM,Uri.parse("file:///fixture"))
        assertTrue(ctx.sharedDocuments(request).isEmpty())
    }
}
