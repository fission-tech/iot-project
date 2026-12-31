namespace IoT.Data;

// Least squares of y on x, alone and with a second variable (load) held constant.
public sealed record Regression(double Slope,double Correlation,double? ControlledSlope,double? ControlledCorrelation,double? ControlSlope)
{
    // How closely y and x still move together after the part that the controls explain is taken out of both, and which share of all movement of y that is. Null if nothing is left to compare.
    public static (double Correlation,double Share)? Partial(double[] y,double[] x,double[][] controls)
    {
        if(y.Length<controls.Length+10) return null;
        double Spread(double[] v) { var mean=v.Average(); return v.Sum(a=>(a-mean)*(a-mean)); }
        // One control after the other, each without what the earlier ones already explain (Gram-Schmidt).
        var used=new List<double[]>();
        double[] Without(double[] v)
        {
            var mean=v.Average();
            var rest=v.Select(a=>a-mean).ToArray();
            foreach(var u in used)
            {
                var share=rest.Zip(u,(a,b)=>a*b).Sum()/u.Sum(b=>b*b);
                rest=rest.Zip(u,(a,b)=>a-share*b).ToArray();
            }
            return rest;
        }
        foreach(var c in controls)
        {
            var rest=Without(c);
            if(rest.Sum(a=>a*a)>1e-6*Math.Max(1e-9,Spread(c))) used.Add(rest);
        }
        var (left,right)=(Without(y),Without(x));
        double yy=left.Sum(a=>a*a),xx=right.Sum(a=>a*a);
        return yy<=1e-6*Spread(y) || xx<=1e-6*Spread(x) || yy<y.Length*1e-4 || xx<x.Length*1e-4 ? null : Math.Clamp(left.Zip(right,(a,b)=>a*b).Sum()/Math.Sqrt(yy*xx),-1,1) is var r ? (r,r*r*yy/Spread(y)) : null;
    }

    public static Regression? Fit(IReadOnlyList<(double Y,double X,double? Control)> rows)
    {
        if(rows.Count<3) return null;
        double my=rows.Average(r=>r.Y),mx=rows.Average(r=>r.X);
        double yy=rows.Sum(r=>(r.Y-my)*(r.Y-my)),xx=rows.Sum(r=>(r.X-mx)*(r.X-mx)),xy=rows.Sum(r=>(r.X-mx)*(r.Y-my));
        // A signal that barely moves has no usable relationship. Readings have a precision of 0.1.
        double least=rows.Count*1e-4;
        if(xx<least || yy<least) return null;
        var simple=new Regression(xy/xx,xy/Math.Sqrt(xx*yy),null,null,null);
        if(rows.Any(r=>r.Control is null)) return simple;
        double mc=rows.Average(r=>r.Control!.Value),cc=rows.Sum(r=>(r.Control!.Value-mc)*(r.Control!.Value-mc));
        double xc=rows.Sum(r=>(r.X-mx)*(r.Control!.Value-mc)),yc=rows.Sum(r=>(r.Y-my)*(r.Control!.Value-mc));
        if(cc<least) return simple with { ControlledSlope=simple.Slope,ControlledCorrelation=simple.Correlation };
        double restX=xx-xc*xc/cc,restY=yy-yc*yc/cc,restXY=xy-xc*yc/cc;
        // Load explains nearly all of one signal, so the two influences cannot be separated.
        if(restX<xx*1e-6 || restY<yy*1e-9) return simple;
        double slope=restXY/restX;
        return simple with { ControlledSlope=slope,ControlledCorrelation=Math.Clamp(restXY/Math.Sqrt(restX*restY),-1,1),
            ControlSlope=(yc-slope*xc)/cc };
    }
}
