import AppKit
import UniformTypeIdentifiers

private class FilesTable: NSTableView {
    var imported: (([URL])->Void)?
    override func draggingEntered(_ sender:NSDraggingInfo)->NSDragOperation {
        sender.draggingPasteboard.availableType(from:[.fileURL]) != nil ? .copy : []
    }
    override func performDragOperation(_ sender:NSDraggingInfo)->Bool {
        guard let urls=sender.draggingPasteboard.readObjects(forClasses:[NSURL.self],options:[.urlReadingFileURLsOnly:true]) as? [URL], !urls.isEmpty else{return false}
        imported?(urls);return true
    }
}
final class SharedFilesWindow:NSObject,NSTableViewDataSource,NSTableViewDelegate,NSWindowDelegate,NSFilePromiseProviderDelegate {
    private let panel=NSWindow(contentRect:NSRect(x:0,y:0,width:720,height:420),styleMask:[.titled,.closable,.resizable],backing:.buffered,defer:false)
    private let table=FilesTable(), status=NSTextField(labelWithString:"Connecting…")
    private let peer:FilesPeer, work=OperationQueue()
    private var items=[PoolEntry](), path:[(Int64,String)]=[], after:Int64=0
    private var busy=false
    private(set) var closed=false
    private var parent:Int64 {path.last?.0 ?? 1}
    init(_ grant:(String,UInt16,String), eligible:@escaping ()->Bool, sessionLost:@escaping ()->Void){
        peer=FilesPeer(grant,eligible:eligible,sessionLost:sessionLost);super.init();work.maxConcurrentOperationCount=1
        panel.title="DeskBridge Shared Files";panel.isReleasedWhenClosed=false;panel.delegate=self
        let root=NSStackView();root.orientation = .vertical;root.alignment = .leading;root.spacing=8
        let top=NSStackView(),actions=NSStackView()
        func button(_ row:NSStackView,_ name:String,_ act:Selector){row.addArrangedSubview(NSButton(title:name,target:self,action:act))}
        button(top,"Up",#selector(up));button(top,"First",#selector(first));button(top,"Next",#selector(next));button(top,"Refresh",#selector(refresh));button(top,"New Folder",#selector(mkdir));button(top,"Cancel transfer",#selector(cancelTransfer))
        button(actions,"Upload…",#selector(uploadPanel));button(actions,"Download…",#selector(save));button(actions,"Copy All…",#selector(all));button(actions,"Delete",#selector(remove));button(actions,"Clear All",#selector(clear))
        let col=NSTableColumn(identifier:NSUserInterfaceItemIdentifier("name"));col.title="Name";col.width=540;table.addTableColumn(col)
        table.delegate=self;table.dataSource=self;table.target=self;table.doubleAction=#selector(enter);table.allowsMultipleSelection=true
        table.registerForDraggedTypes([.fileURL]);table.setDraggingSourceOperationMask(.copy,forLocal:false)
        table.imported={ [weak self] urls in self?.upload(urls) }
        let scroll=NSScrollView();scroll.documentView=table;scroll.hasVerticalScroller=true
        for view in [top,actions,scroll,status] as [NSView]{root.addArrangedSubview(view)}
        let body=panel.contentView!;root.translatesAutoresizingMaskIntoConstraints=false;body.addSubview(root)
        NSLayoutConstraint.activate([root.leadingAnchor.constraint(equalTo:body.leadingAnchor,constant:10),root.trailingAnchor.constraint(equalTo:body.trailingAnchor,constant:-10),root.topAnchor.constraint(equalTo:body.topAnchor,constant:10),root.bottomAnchor.constraint(equalTo:body.bottomAnchor,constant:-10),scroll.widthAnchor.constraint(equalTo:root.widthAnchor)])
        panel.center();refresh()
    }
    func present(){panel.makeKeyAndOrderFront(nil);NSApp.activate(ignoringOtherApps:true)}
    func retire(){closed=true;peer.stop();panel.close()}
    func windowWillClose(_ n:Notification){closed=true;peer.stop()}
    @objc private func cancelTransfer(){retire()}
    func numberOfRows(in tableView:NSTableView)->Int{items.count}
    func tableView(_ tableView:NSTableView,objectValueFor column:NSTableColumn?,row:Int)->Any?{
        let i=items[row];return i.Directory ? "▸ "+i.Name : i.Name+"   ("+ByteCountFormatter.string(fromByteCount:i.Size,countStyle:.file)+")"
    }
    private func selected()->[PoolEntry]{table.selectedRowIndexes.compactMap{items.indices.contains($0) ? items[$0] : nil}}
    @objc private func enter(){guard !busy,items.indices.contains(table.clickedRow),items[table.clickedRow].Directory else{return};let i=items[table.clickedRow];path.append((i.Id,i.Name));first()}
    @objc private func up(){guard !busy else{return};_=path.popLast();first()}
    @objc private func first(){guard !busy else{return};after=0;refresh()}
    @objc private func next(){guard !busy,let last=items.last else{return};after=last.Id;refresh()}
    private func run(_ action:@escaping (FileCopies)throws->Void){
        guard !busy,!closed else{return};busy=true;let p=parent,cursor=after;status.stringValue="Working…"
        let hint="/"+path.map{$0.1}.joined(separator:"/")
        work.addOperation{[self] in
            do{
                let copies=FileCopies(peer)
                copies.progress={n in DispatchQueue.main.async{self.status.stringValue="Transferred "+ByteCountFormatter.string(fromByteCount:n,countStyle:.file)}}
                try action(copies)
                let list=try peer.call("list",["Parent":p,"Offset":cursor]).0.Items ?? []
                let info=try peer.call("status").0
                DispatchQueue.main.async{self.items=list;self.table.reloadData();self.busy=false;self.status.stringValue=hint+"   Used "+String(info.Used)+" B · Available "+String(info.Available)+" B"}
            }catch{DispatchQueue.main.async{self.busy=false;self.status.stringValue=String(describing:error)}}
        }
    }
    @objc private func refresh(){run{_ in}}
    private func confirm(_ text:String)->Bool{let a=NSAlert();a.messageText=text;a.addButton(withTitle:"Cancel");a.addButton(withTitle:"Delete");return a.runModal() == .alertSecondButtonReturn}
    @objc private func mkdir(){
        guard !busy else{return};let a=NSAlert();a.messageText="New folder";let text=NSTextField(frame:NSRect(x:0,y:0,width:280,height:26));a.accessoryView=text
        a.addButton(withTitle:"Create");a.addButton(withTitle:"Cancel");a.window.initialFirstResponder=text
        guard a.runModal() == .alertFirstButtonReturn else{return};let name=text.stringValue,p=parent;run{_ in _=try self.peer.call("mkdir",["Parent":p,"Name":name])}
    }
    @objc private func uploadPanel(){guard !busy else{return};let p=NSOpenPanel();p.canChooseDirectories=true;p.canChooseFiles=true;p.allowsMultipleSelection=true;if p.runModal() == .OK{upload(p.urls)}}
    private func upload(_ urls:[URL]){let p=parent;run{copy in for url in urls {let access=url.startAccessingSecurityScopedResource();defer{if access{url.stopAccessingSecurityScopedResource()}};try copy.upload(url,parent:p)}}}
    @objc private func save(){downloadSelection(false)}
    @objc private func all(){downloadSelection(true)}
    private func downloadSelection(_ all:Bool){
        guard !busy else{return};let chosen=selected();if !all && chosen.isEmpty{return}
        let p=NSOpenPanel();p.canChooseDirectories=true;p.canChooseFiles=false
        guard p.runModal() == .OK,let dir=p.url else{return}
        run{copy in let access=dir.startAccessingSecurityScopedResource();defer{if access{dir.stopAccessingSecurityScopedResource()}}
            func download(_ item:PoolEntry)throws{let name=try FileCopies.component(item.Name);try copy.download(item,to:dir.appendingPathComponent(name))}
            if all {try copy.each(1,download)}else{for i in chosen{try download(i)}}
        }
    }
    @objc private func remove(){let chosen=selected();guard !busy,!chosen.isEmpty,confirm("Delete selected pool items and their contents?") else{return};run{_ in for i in chosen{_=try self.peer.call("remove",["Id":i.Id])}}}
    @objc private func clear(){guard !busy,confirm("Clear every file and folder from the Host pool?") else{return};path=[];after=0;run{_ in _=try self.peer.call("clear")}}
    func tableView(_ tableView:NSTableView,pasteboardWriterForRow row:Int)->NSPasteboardWriting?{
        guard !busy,!closed,items.indices.contains(row) else{return nil};let i=items[row]
        guard (try? FileCopies.component(i.Name)) != nil else { return nil }
        let promise=NSFilePromiseProvider(fileType:i.Directory ? UTType.folder.identifier : UTType.data.identifier,delegate:self);promise.userInfo=i;return promise
    }
    func filePromiseProvider(_ provider:NSFilePromiseProvider,fileNameForType type:String)->String{
        guard let entry=provider.userInfo as? PoolEntry, let name=try? FileCopies.component(entry.Name) else { return "file" }
        return name
    }
    func operationQueue(for filePromiseProvider:NSFilePromiseProvider)->OperationQueue{work}
    func filePromiseProvider(_ provider:NSFilePromiseProvider,writePromiseTo url:URL,completionHandler:@escaping (Error?)->Void){
        guard let entry=provider.userInfo as? PoolEntry else{completionHandler(WireError("Missing selection"));return}
        do{try FileCopies(peer).download(entry,to:url);completionHandler(nil)}catch{completionHandler(error)}
    }
}
