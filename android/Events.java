package local.audiodelivery;

import android.content.Context;
import java.io.*;

final class Events {
    private static java.util.ArrayDeque<String> recent;
    private static String preview;

    static String version(Context c){
        try {
            return c.getPackageManager().getPackageInfo(c.getPackageName(),0).versionName;
        }catch(android.content.pm.PackageManager.NameNotFoundException missing){
            return "—";
        }
    }

    private static void remember(String line){
        int split=line.indexOf(" · ");
        if(split<19)return;
        String message=line.substring(split+3);
        if(message.startsWith("Состояние:"))return;
        if(message.startsWith("Трансляция остановлена ·"))message="Трансляция остановлена";
        recent.addFirst(line.substring(11,19)+"   "+message);
        if(recent.size()>8)recent.removeLast();
        preview=null;
    }
    static synchronized String recent(Context c){
        if(recent==null){
            recent=new java.util.ArrayDeque<>();
            for(String line:read(c).split("\n"))remember(line);
        }
        if(preview==null)preview=recent.isEmpty()?"Событий пока нет":String.join("\n\n",recent);
        return preview;
    }
    static synchronized void add(Context c,String event) {
        try {
            File f=new File(c.getFilesDir(),"events.txt");
            if(f.length()>32768) { File old=new File(c.getFilesDir(),"events.old"); old.delete(); f.renameTo(old); }
            String line=new java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss.SSS Z",java.util.Locale.ROOT).format(new java.util.Date())+" · "+event;
            if(recent!=null)remember(line);
            try(FileWriter w=new FileWriter(f,true)) { w.write(line+"\n"); }
        } catch(IOException ignored) {}
    }
    static synchronized String read(Context c) {
        StringBuilder text=new StringBuilder();
        for(String name:new String[]{"events.old","events.txt"}) {
            try(BufferedReader in=new BufferedReader(new InputStreamReader(new FileInputStream(new File(c.getFilesDir(),name)),java.nio.charset.StandardCharsets.UTF_8))){
                String line;while((line=in.readLine())!=null)text.append(line).append('\n');
            }catch(IOException ignored){}
        }
        return text.length()==0?"Событий пока нет":text.toString();
    }
}
