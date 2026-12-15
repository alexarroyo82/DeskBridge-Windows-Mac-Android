package local.deskbridge.mobile

import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Process
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.*
import org.json.JSONObject

internal fun android.content.Context.sharedDocuments(intent:Intent?):List<Uri>{
    if(intent==null || intent.action !in setOf(Intent.ACTION_SEND,Intent.ACTION_SEND_MULTIPLE)||
        intent.flags and Intent.FLAG_GRANT_READ_URI_PERMISSION==0)return emptyList()
    @Suppress("DEPRECATION") val extras=if(intent.action==Intent.ACTION_SEND_MULTIPLE)
        intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM).orEmpty() else listOfNotNull(intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))
    val clips=intent.clipData
    val streams=if(extras.isNotEmpty())extras else if(clips!=null&&clips.itemCount in 1..64)
        (0 until clips.itemCount).mapNotNull{clips.getItemAt(it).uri} else emptyList()
    if(streams.size !in 1..64)return emptyList()
    return streams.distinct().takeIf{items->items.all{uri->
        uri.scheme=="content" && !uri.authority.isNullOrBlank() &&
        checkUriPermission(uri,Process.myPid(),Process.myUid(),Intent.FLAG_GRANT_READ_URI_PERMISSION)==PackageManager.PERMISSION_GRANTED
    }}?:emptyList()
}

@OptIn(ExperimentalLayoutApi::class)
@Composable internal fun PoolScreen(model:MobileModel,incoming:List<Uri>,shareGeneration:Long,visible:Boolean,done:()->Unit){
    val ctx=LocalContext.current
    val scope=rememberCoroutineScope()
    val epoch by model.files.changes.collectAsState()
    var rows by remember(epoch){mutableStateOf(emptyList<PoolEntry>())}
    var path by remember(model.filePairScope){mutableStateOf(listOf(0L to "Shared Files"))}
    var selected by remember(model.filePairScope){mutableStateOf(emptySet<Long>())}
    var queue by remember(shareGeneration,model.filePairScope){mutableStateOf(incoming)}
    var names by remember(queue){mutableStateOf(emptyList<String>())}
    var tree by remember(model.filePairScope){mutableStateOf<Uri?>(null)}
    var notice by remember{mutableStateOf("")}
    var capacity by remember(epoch){mutableStateOf("")}
    var progress by remember{mutableStateOf("")}
    var folder by remember{mutableStateOf("")}
    var confirm by remember(epoch){mutableStateOf("")}
    var op by remember{mutableStateOf<FileOperation?>(null)}
    var busy by remember{mutableStateOf(false)}
    var listing by remember{mutableStateOf(false)}
    var refresh by remember{mutableIntStateOf(0)}
    val parent=path.last().first
    var pages by remember(epoch,parent){mutableStateOf(listOf(0L))}
    val after=pages.last()
    val available=model.files.allowed
    var listed by remember(epoch,parent,after){mutableStateOf(false)}
    val activity=androidx.activity.compose.LocalActivity.current as? MainActivity
    val picks=rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()){uris->
        activity?.pickerFinished()
        if(uris.size<=64)queue=uris.filter{it.scheme=="content"}.distinct() else notice="Select up to 64 files at a time."
    }
    val destination=rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()){uri->
        activity?.pickerFinished()
        if(uri!=null)tree=uri
    }
    var openingPicker by remember{mutableStateOf(false)}
    fun pick(launch:()->Unit){
        if(openingPicker||busy)return
        scope.launch{
            openingPicker=true
            try{
                model.preparePicker()
                if(activity!=null&&activity.hasWindowFocus()&&!activity.isFinishing&&
                    !ctx.getSystemService(android.app.KeyguardManager::class.java).isKeyguardLocked)launch()
                else model.setEligible(false)
            }catch(e:Exception){activity?.pickerFinished();notice="Document picker unavailable."}
            finally{openingPicker=false}
        }
    }
    LaunchedEffect(queue){names=withContext(Dispatchers.IO){queue.map{runCatching{PoolDocuments.metadata(ctx.contentResolver,it).first}.getOrDefault("Unavailable document")}}}
    DisposableEffect(Unit){onDispose{op?.cancel()}}
    fun run(action:suspend (PoolChannel,FileOperation)->Unit){
        if(busy||listing)return
        val lease=runCatching{model.files.acquire()}.getOrElse{notice="Allow Android in Host Shared Files.";return}
        op=lease;busy=true;notice="";progress=""
        scope.launch{
            try{withContext(Dispatchers.IO){lease.connect().use{action(it,lease)}}}
            catch(_:CancellationException){throw CancellationException()}
            catch(e:Exception){notice=when(e){
                is java.net.SocketException->"File session closed or cancelled."
                is IllegalStateException,is IllegalArgumentException,is java.io.IOException->e.message?.take(140)?:"File operation failed."
                else->"File operation failed. Check the document provider and Host permission."
            }}
            finally{model.files.release(lease);op=null;busy=false;progress=""}
        }
    }
    LaunchedEffect(visible,parent,after,epoch,refresh,busy){
        if(!visible||!available||busy)return@LaunchedEffect
        val lease=runCatching{model.files.acquire()}.getOrNull()?:return@LaunchedEffect
        listing=true
        try{
            val (list,space)=withContext(Dispatchers.IO){lease.connect().use{it.list(parent,after) to it.call("status").first}}
            listed=true;rows=list;selected=selected.intersect(list.map{it.id}.toSet())
            capacity="Used "+android.text.format.Formatter.formatFileSize(ctx,space.getLong("Used"))+" · available "+android.text.format.Formatter.formatFileSize(ctx,space.getLong("Available"))
        }catch(_:CancellationException){throw CancellationException()}
        catch(_:Exception){notice="Listing unavailable. Refresh after checking Host permission."}
        finally{model.files.release(lease);listing=false}
    }
    fun leave(){done()}
    BackHandler(enabled=visible){leave()}
    // Keep an active transfer on its file-only dispatcher while the owner uses the trackpad.
    if(!visible)return
    Scaffold{insets->Column(Modifier.fillMaxSize().padding(insets).padding(12.dp)){
        Row(horizontalArrangement=Arrangement.spacedBy(10.dp)){TextButton(onClick=::leave){Text("Controller")};Text("Shared Files",style=MaterialTheme.typography.titleLarge)}
        Text(path.joinToString(" / "){it.second})
        Text(if(available)capacity else "Choose documents or a download folder, then allow Android in Host Shared Files.")
        FlowRow{
            TextButton(enabled=!busy,onClick={pick{picks.launch(arrayOf("*/*"))}}){Text("Choose files")}
            TextButton(enabled=!busy,onClick={pick{destination.launch(tree)}}){Text(if(tree==null)"Choose download folder" else "Change download folder")}
            TextButton(enabled=available&&!busy&&!listing,onClick={refresh++}){Text("Refresh")}
            if(path.size>1)TextButton(enabled=!busy,onClick={path=path.dropLast(1);selected=emptySet()}){Text("Up")}
        }
        if(pages.size>1||rows.size==32)Row{
            TextButton(enabled=!busy&&!listing&&pages.size>1,onClick={selected=emptySet();pages=pages.dropLast(1)}){Text("Previous items")}
            TextButton(enabled=!busy&&!listing&&rows.size==32,onClick={selected=emptySet();pages=pages+rows.last().id}){Text("Next items")}
        }
        if(queue.isNotEmpty()){
            Text(names.joinToString(", ").take(200))
            Button(enabled=available&&listed&&!busy&&!listing,onClick={
                val batch=queue
                run{channel,lease->
                    for((i,uri) in batch.withIndex()){
                        PoolDocuments.upload(ctx,channel,lease,parent,uri){n,total->progress="Uploading "+(i+1)+"/"+batch.size+" · "+n+"/"+total+" bytes"}
                        withContext(Dispatchers.Main){queue=queue-uri}
                    }
                    notice="Upload complete."
                }
            }){Text("Upload "+queue.size+" here")}
        }
        FlowRow{
            TextButton(enabled=available&&listed&&!busy&&!listing,onClick={folder="";confirm="folder"}){Text("New folder")}
            TextButton(enabled=available&&listed&&!busy&&!listing&&selected.isNotEmpty()&&tree!=null&&rows.none{it.id in selected&&it.folder},onClick={
                val items=rows.filter{it.id in selected};val target=tree!!
                run{ch,lease->for((i,item) in items.withIndex()){
                    PoolDocuments.download(ctx,ch,lease,target,item){n,total->progress="Downloading "+(i+1)+"/"+items.size+" · "+n+"/"+total+" bytes"}
                };tree=null;notice="Downloads verified."}
            }){Text("Download selected")}
            TextButton(enabled=available&&listed&&!busy&&!listing&&selected.isNotEmpty(),onClick={confirm="delete"}){Text("Delete selected")}
            TextButton(enabled=available&&listed&&!busy&&!listing,onClick={confirm="clear"}){Text("Clear All")}
        }
        if(busy)TextButton(onClick={op?.cancel()}){Text("Cancel transfer")}
        if(listing)Text("Loading files…")
        if(progress.isNotEmpty())Text(progress)
        if(notice.isNotEmpty())Text(notice)
        LazyColumn{items(rows,key={it.id}){item->Row{
            Checkbox(checked=item.id in selected,enabled=!busy,onCheckedChange={selected=if(it)selected+item.id else selected-item.id})
            TextButton(enabled=!busy,onClick={if(item.folder){path=path+(item.id to item.name);selected=emptySet()}else selected=if(item.id in selected)selected-item.id else selected+item.id}){Text(item.name+if(item.folder)" /" else "")}
        }}}
    }}
    if(confirm.isNotEmpty())AlertDialog(onDismissRequest={confirm=""},title={Text(when(confirm){"folder"->"Create folder";"delete"->"Delete selected shared items?";else->"Clear the entire shared pool?"})},
        text={if(confirm=="folder")OutlinedTextField(folder,{folder=it},singleLine=true,label={Text("Folder name")})else Text("This affects the shared pool on all devices. Downloaded copies stay on your phone.")},
        dismissButton={TextButton(onClick={confirm=""}){Text("Cancel")}},
        confirmButton={TextButton(onClick={val kind=confirm;val ids=selected;val name=folder;confirm=""
            run{c,_->when(kind){"folder"->c.call("mkdir",JSONObject().put("Parent",parent).put("Name",name));"delete"->ids.forEach{c.call("remove",JSONObject().put("Id",it))};else->c.call("clear")}
                if(kind=="clear")path=listOf(0L to "Shared Files");selected=emptySet()}
        }){Text(if(confirm=="folder")"Create" else "Confirm")}})
}

