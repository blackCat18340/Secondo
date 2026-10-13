package com.screenbridge.client;

import android.app.Instrumentation;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Insets;
import android.graphics.RectF;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowInsets;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.File;
import java.io.FileOutputStream;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.util.ArrayDeque;
import java.util.Collections;

final class DeckNavigationRenderChecks {
    static void run(Instrumentation test) throws Exception {
        for (int[] size : new int[][] {{375,812}, {812,375}, {1280,800}})
            for (int[] grid : new int[][] {{3,3}, {6,3}, {12,12}})
                for (int pages : new int[] {2,4,12}) render(test,size[0],size[1],grid[0],grid[1],pages);
    }

    private static void render(Instrumentation test,int widthDp,int heightDp,int columns,int rows,int pageCount) throws Exception {
        VirtualDeckView view = new VirtualDeckView(test.getTargetContext(),new VirtualDeckView.EventSink() {
            public void send(String id,String event,boolean active) { throw new AssertionError("Navigation sent a key action"); }
            public void sendLevel(String id,int level) { throw new AssertionError("Navigation sent a level"); }
            public void sendColor(String id,String color) { throw new AssertionError("Navigation sent a color"); }
            public void sendTrack(String id,String row) { throw new AssertionError("Navigation played a track"); }
        });
        float density=view.getResources().getDisplayMetrics().density;
        int width=Math.round(widthDp*density),height=Math.round(heightDp*density);
        JSONArray pages=new JSONArray();
        for(int i=0;i<pageCount;i++) pages.put(new JSONObject().put("id","page-"+i).put("buttons",new JSONArray()));
        view.showLayout(VirtualDeckLayout.from(new JSONObject().put("version",3).put("columns",columns).put("rows",rows)
            .put("pages",pages)),Collections.emptyMap());
        view.measure(View.MeasureSpec.makeMeasureSpec(width,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(height,View.MeasureSpec.EXACTLY));
        view.layout(0,0,width,height);
        Method draw=VirtualDeckView.class.getDeclaredMethod("drawNavigation",Canvas.class); draw.setAccessible(true);
        Bitmap navigation=Bitmap.createBitmap(width,height,Bitmap.Config.ARGB_8888);
        draw.invoke(view,new Canvas(navigation));
        RectF home=(RectF)field(view,"navHome"),previous=(RectF)field(view,"navPrevious"),dots=(RectF)field(view,"navDots"),next=(RectF)field(view,"navNext");
        if(!(home.right<previous.left&&previous.right<dots.left&&dots.right<next.left))
            throw new AssertionError("Expected Home / Previous / dots / Next order");
        if(Math.abs((home.left+next.right)/2-width/2f)>1||Math.abs(dots.centerY()-home.centerY())>1)
            throw new AssertionError("Navigation is not one centered row");
        for(RectF at:new RectF[]{home,previous,next}) {
            if(at.width()<48*density-.1f||at.height()<48*density-.1f) throw new AssertionError("A small glyph lost its touch target");
            if(navigation.getPixel((int)(at.left+2*density),(int)(at.top+2*density))!=Color.TRANSPARENT)
                throw new AssertionError("A navigation card or button background remains");
        }
        if(home.left<16*density||next.right>width-16*density||Math.abs(home.bottom-height)>1)
            throw new AssertionError("Navigation is not docked within the screen edges");
        int top=height,bottom=-1;
        for(int y=(int)home.top;y<height;y++) for(int x=(int)home.left;x<Math.ceil(next.right);x++)
            if(Color.alpha(navigation.getPixel(x,y))>80) { top=Math.min(top,y); bottom=Math.max(bottom,y); }
        if(bottom<top||bottom-top>19*density) throw new AssertionError("Auxiliary navigation became too large");
        if(height-bottom<2*density||height-bottom>6*density)
            throw new AssertionError("Navigation glyphs have extra bottom whitespace or are clipped");
        float glyphY=(Float)field(view,"navigationGlyphY");
        Method hit=VirtualDeckView.class.getDeclaredMethod("navigationAt",float.class,float.class); hit.setAccessible(true);
        if((Integer)hit.invoke(view,dots.centerX(),dots.centerY())!=-1
            ||(Integer)hit.invoke(view,home.centerX(),home.bottom+density)!=-1)
            throw new AssertionError("Page dots or system gesture area trigger navigation");
        Method gridMethod=VirtualDeckView.class.getDeclaredMethod("grid",VirtualDeckLayout.class); gridMethod.setAccessible(true);
        VirtualDeckLayout layout=(VirtualDeckLayout)field(view,"layout"); Object grid=gridMethod.invoke(view,layout);
        float cell=(Float)field(grid,"cellHeight"),gap=(Float)field(grid,"gap"),gridTop=(Float)field(grid,"top");
        float keysBottom=gridTop+layout.rows*cell+(layout.rows-1)*gap;
        if(keysBottom>home.top+1) throw new AssertionError("Navigation touch area covers the keys at "+widthDp+"x"+heightDp+", "+columns+"x"+rows);
        float panelTop=gridTop-cell*VirtualDeckStyle.PANEL_PADDING_RATIO;
        float panelBottom=keysBottom+cell*VirtualDeckStyle.PANEL_PADDING_RATIO;
        if(widthDp>heightDp&&columns==rows&&(panelTop>5*density||height-panelBottom>48*density))
            throw new AssertionError("Square landscape deck has excessive vertical whitespace");
        touch(view,MotionEvent.ACTION_DOWN,next.centerX(),glyphY);
        touch(view,MotionEvent.ACTION_UP,next.centerX(),glyphY); checkPage(view,1);
        tap(view,home); checkPage(view,0);
        tap(view,next); checkPage(view,1);
        tap(view,previous); checkPage(view,0);
        tap(view,previous); checkPage(view,pageCount-1);
        @SuppressWarnings("unchecked") ArrayDeque<Integer> history=(ArrayDeque<Integer>)field(view,"pageHistory");
        history.push(1); tap(view,home); checkPage(view,0);
        if(!history.isEmpty()) throw new AssertionError("Home did not clear page history");
        touch(view,MotionEvent.ACTION_DOWN,next.centerX(),next.centerY());
        navigation.eraseColor(Color.TRANSPARENT); draw.invoke(view,new Canvas(navigation));
        if(navigation.getPixel((int)(next.left+2*density),(int)(next.top+2*density))!=Color.TRANSPARENT)
            throw new AssertionError("Pressed navigation gained a card");
        touch(view,MotionEvent.ACTION_UP,next.centerX(),next.top-density); checkPage(view,0);
        touch(view,MotionEvent.ACTION_DOWN,next.centerX(),next.centerY());
        touch(view,MotionEvent.ACTION_CANCEL,next.centerX(),next.centerY()); checkPage(view,0);
        if((Integer)field(view,"navPressed")!=-1) throw new AssertionError("Cancelled navigation remains pressed");
        int systemBarHeight=Math.round(24*density);
        WindowInsets visibleBars=new WindowInsets.Builder().setInsets(WindowInsets.Type.navigationBars(),Insets.of(0,0,0,systemBarHeight))
            .setVisible(WindowInsets.Type.navigationBars(),true).build();
        view.dispatchApplyWindowInsets(visibleBars);
        int insetBeforeDraw=(Integer)field(view,"navigationBottomInset");
        navigation.eraseColor(Color.TRANSPARENT); draw.invoke(view,new Canvas(navigation));
        if(Math.abs(next.bottom-(height-systemBarHeight))>1
            ||(Integer)hit.invoke(view,next.centerX(),height-density)!=-1)
            throw new AssertionError("Navigation covers the visible Android navigation bar: bottom="+next.bottom+", height="+height
                +", expectedInset="+systemBarHeight+", actualInset="+field(view,"navigationBottomInset")
                +", beforeDraw="+insetBeforeDraw+", visible="+visibleBars.isVisible(WindowInsets.Type.navigationBars())
                +", reportedInset="+visibleBars.getInsets(WindowInsets.Type.navigationBars()).bottom);
        view.dispatchApplyWindowInsets(new WindowInsets.Builder().setInsets(WindowInsets.Type.navigationBars(),Insets.of(0,0,0,systemBarHeight))
            .setVisible(WindowInsets.Type.navigationBars(),false).build());
        navigation.eraseColor(Color.TRANSPARENT); draw.invoke(view,new Canvas(navigation));
        if(Math.abs(next.bottom-height)>1) throw new AssertionError("Hidden Android navigation bar left a bottom gap");
        if(pageCount==4&&columns==6&&rows==3) {
            Bitmap screen=Bitmap.createBitmap(width,height,Bitmap.Config.ARGB_8888); view.draw(new Canvas(screen));
            save(test,screen,"navigation-"+widthDp+"x"+heightDp+".png"); screen.recycle();
            navigation.eraseColor(Color.TRANSPARENT); draw.invoke(view,new Canvas(navigation));
            Bitmap crop=Bitmap.createBitmap(navigation,(int)home.left,(int)home.top,(int)Math.ceil(next.right-home.left),(int)Math.ceil(home.height()));
            save(test,crop,"navigation-row-"+widthDp+"x"+heightDp+".png"); crop.recycle();
        }
        navigation.recycle(); view.disconnect();
    }
    private static void checkPage(VirtualDeckView view,int expected) throws Exception {
        if((Integer)field(view,"pageIndex")!=expected) throw new AssertionError("Navigation did not select page "+expected);
    }
    private static Object field(Object target,String name) throws Exception {
        Field field=target.getClass().getDeclaredField(name); field.setAccessible(true); return field.get(target);
    }
    private static void tap(VirtualDeckView view,RectF target) {
        touch(view,MotionEvent.ACTION_DOWN,target.centerX(),target.centerY());
        touch(view,MotionEvent.ACTION_UP,target.centerX(),target.centerY());
    }
    private static void touch(VirtualDeckView view,int action,float x,float y) {
        long now=SystemClock.uptimeMillis(); MotionEvent event=MotionEvent.obtain(now,now,action,x,y,0);
        view.dispatchTouchEvent(event); event.recycle();
    }
    private static void save(Instrumentation test,Bitmap bitmap,String name) throws Exception {
        try(FileOutputStream stream=new FileOutputStream(new File(test.getTargetContext().getExternalFilesDir(null),name))) {
            bitmap.compress(Bitmap.CompressFormat.PNG,100,stream);
        }
    }
}
