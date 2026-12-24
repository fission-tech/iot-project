namespace IoT.Data;

// Least squares of y on x, alone and with a second variable (load) held constant.
public sealed record Regression(double Slope,double Correlation,double? ControlledSlope,double? ControlledCorrelation,double? ControlSlope)
{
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
