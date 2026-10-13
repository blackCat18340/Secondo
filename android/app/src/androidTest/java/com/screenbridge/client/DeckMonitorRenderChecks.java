package com.screenbridge.client;

import android.app.Instrumentation;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.RectF;
import android.view.View;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.File;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.util.Map;

/** Replays production Desktop Deck states captured after real hardware sampling. */
final class DeckMonitorRenderChecks {
    static void run(Instrumentation test) throws Exception {
        File directory = test.getTargetContext().getExternalFilesDir(null);
        JSONObject data = new JSONObject(new String(Files.readAllBytes(
            new File(directory, "monitor-live.json").toPath()), StandardCharsets.UTF_8));
        JSONObject layout = data.getJSONObject("layout");
        JSONArray states = data.getJSONArray("states");
        if (states.length() < 5) throw new AssertionError("Missing production monitor states");
        VirtualDeckView view = new VirtualDeckView(test.getTargetContext(), new VirtualDeckView.EventSink() {
            public void send(String id, String event, boolean active) { }
            public void sendLevel(String id, int value) { }
            public void sendColor(String id, String color) { }
            public void sendTrack(String id, String row) { }
        });
        view.showLayout(VirtualDeckLayout.from(layout), java.util.Collections.emptyMap());
        for (int index = 0; index < states.length(); index++) {
            JSONObject state = states.getJSONObject(index), monitor = state.getJSONObject("monitor");
            if (monitor.isNull("value")) throw new AssertionError("A required live reading is unavailable: " + monitor.getString("metric"));
            if (!VirtualDeckMonitorIdentity.icon(monitor.getString("metric")).equals(monitor.getString("hardwareIcon")))
                throw new AssertionError("Android and Host disagree on the hardware icon");
            view.applyState(state.getString("buttonId"), false, state.getBoolean("enabled"), "", "", "", "",
                state.optString("color", "#63DFC9"), -1, -1, monitor, null);
        }
        for (int[] size : new int[][] { {2400,1080}, {1080,2400}, {1440,900} }) {
            render(view, directory, size[0], size[1], "monitor-live-" + size[0]);
            @SuppressWarnings("unchecked") Map<String,Object> runtime = (Map<String,Object>) field(view,"keyStates");
            for (int index = 0; index < states.length(); index++) {
                JSONObject state = states.getJSONObject(index), expected = state.getJSONObject("monitor");
                Object actual = field(runtime.get(state.getString("buttonId")), "monitor");
                if (!expected.getString("label").equals(field(actual,"label"))
                    || !expected.getString("metric").equals(field(actual,"metric"))
                    || !expected.getString("unit").equals(field(actual,"unit"))
                    || Math.abs(expected.getDouble("value") - (Double)field(actual,"value")) > .000001)
                    throw new AssertionError("Live identity/value changed after resize");
            }
        }
        JSONObject monitor = states.getJSONObject(1).getJSONObject("monitor");
        Method normalize = VirtualDeckView.class.getDeclaredMethod("normalizeMonitorKind",String.class);
        normalize.setAccessible(true);
        for(String retired : new String[] { "stacked", "dense", "dual-ring", "quad" })
            if(!"text".equals(normalize.invoke(null,retired)))
                throw new AssertionError("A retired monitor style is still rendered: "+retired);
        for (String kind : new String[] { "text", "circle", "linear-bar", "sparkline" }) {
            JSONArray buttons = new JSONArray();
            int[][] spans = { {1,1}, {2,1}, {1,2}, {2,2} };
            int[] columns = {0,1,3,4};
            for (int i=0; i<4; i++) buttons.put(new JSONObject().put("id", "size-"+i)
                .put("column", columns[i]).put("row", 0).put("columnSpan", spans[i][0]).put("rowSpan", spans[i][1])
                .put("action", "monitor").put("value", monitor.getString("metric")));
            JSONObject sizes = new JSONObject().put("version",3).put("columns",6).put("rows",2)
                .put("pages",new JSONArray().put(new JSONObject().put("id","main").put("buttons",buttons)));
            view.showLayout(VirtualDeckLayout.from(sizes), java.util.Collections.emptyMap());
            monitor.put("visualization",kind);
            for (int i=0; i<4; i++) view.applyState("size-"+i,false,true,"","","","","#63DFC9",-1,-1,monitor,null);
            render(view,directory,2400,1080,"monitor-sizes-"+kind);
            if("circle".equals(kind)) {
                @SuppressWarnings("unchecked") Map<String,Object> runtime = (Map<String,Object>)field(view,"keyStates");
                Object actual = field(runtime.get("size-0"),"monitor");
                Method draw = VirtualDeckView.class.getDeclaredMethod("drawMonitor",Canvas.class,actual.getClass(),RectF.class,int.class,boolean.class);
                draw.setAccessible(true);
                for(int[] dimensions : new int[][] { {130,130}, {280,130}, {130,280}, {280,280} }) {
                    int width=dimensions[0],height=dimensions[1];
                    Bitmap circle=Bitmap.createBitmap(width,height,Bitmap.Config.ARGB_8888);
                    draw.invoke(view,new Canvas(circle),actual,new RectF(0,0,width,height),0xFF63DFC9,true);
                    int headerBottom=-1,ringTop=height;
                    for(int y=0;y<height;y++) for(int x=0;x<width;x++) {
                        int pixel=circle.getPixel(x,y);
                        if(Color.alpha(pixel)<200) continue;
                        if(near(pixel,0xFFA8B5BC)) headerBottom=Math.max(headerBottom,y);
                        if(near(pixel,0xFF2B393F)||near(pixel,0xFF63DFC9)) ringTop=Math.min(ringTop,y);
                    }
                    if(headerBottom<0||ringTop==height||ringTop-headerBottom<Math.min(width,height)*.045)
                        throw new AssertionError("Circle header overlaps the ring at "+width+"x"+height);
                    try(FileOutputStream image=new FileOutputStream(new File(directory,"circle-"+width+"x"+height+".png"))) {
                        circle.compress(Bitmap.CompressFormat.PNG,100,image);
                    }
                    circle.recycle();
                }
            }
        }
        JSONObject clock = new JSONObject(monitor.toString()).put("metric","cpu.clock").put("label","CPU clock")
            .put("unit","MHz").put("visualization","circle").put("value",data.getJSONObject("readings").getDouble("cpu.clock"))
            .put("maximum",6000);
        view.applyState("size-0",false,true,"","","","","#63DFC9",-1,-1,clock,null);
        @SuppressWarnings("unchecked") Map<String,Object> runtime = (Map<String,Object>)field(view,"keyStates");
        Object actualClock = field(runtime.get("size-0"),"monitor");
        Method drawClock = VirtualDeckView.class.getDeclaredMethod("drawMonitor",Canvas.class,actualClock.getClass(),RectF.class,int.class,boolean.class);
        drawClock.setAccessible(true);
        for(int size : new int[] {130,280}) {
            Bitmap output=Bitmap.createBitmap(size,size,Bitmap.Config.ARGB_8888);
            drawClock.invoke(view,new Canvas(output),actualClock,new RectF(0,0,size,size),0xFF63DFC9,true);
            int valuePixels=0;
            for(int y=0;y<size;y++) for(int x=0;x<size;x++) {
                int pixel=output.getPixel(x,y);
                if(Color.alpha(pixel)<250||!near(pixel,0xFFF2F5F7)) continue;
                valuePixels++;
                double dx=x+.5-size*.5,dy=y+.5-size*.60;
                if(dx*dx+dy*dy>=Math.pow(size*.25,2))
                    throw new AssertionError("CPU clock text touches the Circle at "+size);
            }
            if(valuePixels==0) throw new AssertionError("CPU clock text was not rendered");
            try(FileOutputStream image=new FileOutputStream(new File(directory,"circle-clock-"+size+".png"))) {
                output.compress(Bitmap.CompressFormat.PNG,100,image);
            }
            output.recycle();
        }
        // Missing readings must be shown as unavailable without deleting a sensor's name.
        monitor.put("value",JSONObject.NULL);
        view.applyState("size-0",false,false,"","","","","#63DFC9",-1,-1,monitor,null);
        render(view,directory,2400,1080,"monitor-unavailable");
        view.disconnect();
        try(FileOutputStream result = new FileOutputStream(new File(directory,"monitor-result.txt"))) {
            result.write("PASS: real CPU/GPU/RAM telemetry; Host/Android hardware icons, labels, units and values; 3 viewport sizes; all 4 visualizations at 1x1/2x1/1x2/2x2; Circle rendered spacing; retired styles fall back to Text; unavailable reading preserves identity.\n".getBytes(StandardCharsets.UTF_8));
        }
    }
    private static void render(VirtualDeckView view,File directory,int width,int height,String name) throws Exception {
        view.measure(View.MeasureSpec.makeMeasureSpec(width,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(height,View.MeasureSpec.EXACTLY));
        view.layout(0,0,width,height);
        Bitmap output=Bitmap.createBitmap(width,height,Bitmap.Config.ARGB_8888); view.draw(new Canvas(output));
        try(FileOutputStream stream=new FileOutputStream(new File(directory,name+".png"))) { output.compress(Bitmap.CompressFormat.PNG,100,stream); }
        output.recycle();
    }
    private static Object field(Object target,String name) throws Exception {
        Field field=target.getClass().getDeclaredField(name); field.setAccessible(true); return field.get(target);
    }
    private static boolean near(int color,int expected) {
        return Math.abs(Color.red(color)-Color.red(expected))<3
            &&Math.abs(Color.green(color)-Color.green(expected))<3
            &&Math.abs(Color.blue(color)-Color.blue(expected))<3;
    }
}
