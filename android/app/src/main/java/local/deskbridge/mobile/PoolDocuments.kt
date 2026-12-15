package local.deskbridge.mobile

import android.content.ContentResolver
import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract as Docs
import android.provider.OpenableColumns
import java.io.File
import java.security.MessageDigest
import java.util.UUID

internal object PoolDocuments {
    private var stagingDir:File?=null
    @Synchronized private fun stage(ctx:Context):File{
        val dir=stagingDir?:File(ctx.cacheDir,"deskbridge-file-staging-v1").also{
            check(it.isDirectory||it.mkdir())
            // First use in this process. An earlier process may have died mid-transfer.
            it.listFiles()?.filter{f->f.isFile&&f.name.startsWith("pending-")}?.forEach{f->f.delete()}
            stagingDir=it
        }
        return File.createTempFile("pending-",null,dir)
    }
    fun metadata(r:ContentResolver,uri:Uri):Pair<String,Long>{
        require(uri.scheme==ContentResolver.SCHEME_CONTENT)
        return r.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE),null,null,null)?.use{
            require(it.moveToFirst())
            val name=it.getString(0)
            validateName(name)
            name to if(it.isNull(1)) -1L else it.getLong(1)
        }?:error("Cannot read selected document")
    }
    private fun validateName(name:String){require(name.isNotBlank()&&name !in setOf(".","..")&&name.none{it=='/'||it=='\\'||it.code<32})}
    fun upload(ctx:Context,channel:PoolChannel,op:FileOperation,parent:Long,uri:Uri,progress:(Long,Long)->Unit){
        val r=ctx.contentResolver;val(name,declared)=metadata(r,uri)
        val available=channel.call("status").first.getLong("Available")
        require(declared<=available){"Pool capacity exceeded"}
        val input=r.openInputStream(uri)?:error("Document unavailable")
        input.use{source->
            if(declared>=0){channel.upload(parent,name,declared,source,progress);return}
            val spool=stage(ctx)
            try{
                val max=minOf(available,(spool.usableSpace-16L*1024*1024).coerceAtLeast(0))
                spool.outputStream().use{out->
                    val buffer=ByteArray(65536);var size=0L
                    while(true){op.checkActive();val n=source.read(buffer);if(n<0)break;require(n>0&&n<=max-size){"Insufficient staging space"};out.write(buffer,0,n);size+=n}
                }
                spool.inputStream().use{channel.upload(parent,name,spool.length(),it,progress)}
            }finally{spool.delete()}
        }
    }
    fun download(ctx:Context,channel:PoolChannel,op:FileOperation,tree:Uri,item:PoolEntry,progress:(Long,Long)->Unit){
        validateName(item.name)
        val r=ctx.contentResolver
        val parent=Docs.buildDocumentUriUsingTree(tree,Docs.getTreeDocumentId(tree))
        val children=Docs.buildChildDocumentsUriUsingTree(tree,Docs.getTreeDocumentId(tree))
        val columns=arrayOf(Docs.Document.COLUMN_DOCUMENT_ID,Docs.Document.COLUMN_DISPLAY_NAME)
        val prior=HashSet<String>()
        r.query(children,columns,null,null,null)?.use{cursor->
            while(cursor.moveToNext()){op.checkActive();prior.add(cursor.getString(0));require(!item.name.equals(cursor.getString(1),true)){"Download name already exists"}}
        }?:error("Destination unavailable")
        op.checkActive()
        // Publish a new document only after validating its exact length and SHA-256.
        val temp=stage(ctx)
        try{
            require(item.size<=temp.usableSpace-16L*1024*1024){"Insufficient staging space"}
            temp.outputStream().use{channel.download(item,it,progress)}
            op.checkActive()
            val uri=Docs.createDocument(r,parent,"application/octet-stream",item.name)?:error("Cannot create document")
            require(uri.authority==tree.authority && Docs.getDocumentId(uri) !in prior){"Destination provider did not create a new document"}
            try{
                temp.inputStream().use{input->(r.openOutputStream(uri,"w")?:error("Cannot write")).use{out->
                    val buffer=ByteArray(65536)
                    while(true){op.checkActive();val n=input.read(buffer);if(n<0)break;out.write(buffer,0,n)}
                }}
                val hash=MessageDigest.getInstance("SHA-256")
                (r.openInputStream(uri)?:error("Cannot verify saved file")).use{input->
                    val buffer=ByteArray(65536)
                    while(true){op.checkActive();val n=input.read(buffer);if(n<0)break;hash.update(buffer,0,n)}
                }
                require(Wire.hex(hash.digest()).equals(item.hash,true)){"Saved document failed verification"}
            }catch(e:Exception){
                if(!runCatching{Docs.deleteDocument(r,uri)}.getOrDefault(false))throw java.io.IOException("Provider could not remove incomplete download",e)
                throw e
            }
        }finally{temp.delete()}
    }
}
