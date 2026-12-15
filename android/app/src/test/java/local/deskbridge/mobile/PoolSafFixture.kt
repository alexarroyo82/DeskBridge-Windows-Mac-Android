package local.deskbridge.mobile

import android.content.*
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract as Docs
import android.provider.OpenableColumns
import java.io.File
import java.util.UUID

// A disposable, local document provider used by the Android JVM test.
internal class PoolSafFixture(private val dir:File):ContentProvider(){
    companion object{const val AUTH="local.deskbridge.test.documents"}
    val tree:Uri=Docs.buildTreeDocumentUri(AUTH,"root")
    private val names=mutableMapOf<String,String>()
    fun input(name:String,bytes:ByteArray):Uri{
        val id=UUID.randomUUID().toString();names[id]=name;File(dir,id).writeBytes(bytes)
        return Docs.buildDocumentUri(AUTH,id)
    }
    fun saved(name:String):ByteArray=File(dir,names.entries.single{it.value==name}.key).readBytes()
    override fun onCreate()=true
    override fun query(uri:Uri,projection:Array<out String>?,selection:String?,args:Array<out String>?,order:String?):Cursor {
        val cols=projection?:arrayOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE)
        val cursor=MatrixCursor(cols)
        val ids=if(uri.lastPathSegment=="children")names.keys.toList() else listOf(Docs.getDocumentId(uri))
        for(id in ids)cursor.addRow(cols.map{col->when(col){Docs.Document.COLUMN_DOCUMENT_ID->id;OpenableColumns.DISPLAY_NAME->names[id];OpenableColumns.SIZE->if(names[id]=="unknown.png")null else File(dir,id).length();else->null}})
        return cursor
    }
    override fun getType(uri:Uri)="application/octet-stream"
    override fun openFile(uri:Uri,mode:String):ParcelFileDescriptor=ParcelFileDescriptor.open(File(dir,Docs.getDocumentId(uri)),ParcelFileDescriptor.parseMode(mode))
    override fun call(method:String,arg:String?,extras:Bundle?):Bundle?{
        if(method=="android:createDocument"){
            val uri=input(extras!!.getString(Docs.Document.COLUMN_DISPLAY_NAME)!!,byteArrayOf())
            return Bundle().apply{putParcelable("uri",uri)}
        }
        if(method=="android:deleteDocument"){val uri=extras!!.getParcelable<Uri>("uri")!!;val id=Docs.getDocumentId(uri);File(dir,id).delete();names.remove(id);return Bundle()}
        return super.call(method,arg,extras)
    }
    override fun insert(uri:Uri,values:ContentValues?):Uri?=error("unsupported")
    override fun update(uri:Uri,v:ContentValues?,s:String?,a:Array<out String>?):Int=error("unsupported")
    override fun delete(uri:Uri,s:String?,a:Array<out String>?):Int=error("unsupported")
}
