import { useMemo } from "react";
import qrcode from "qrcode-generator";

export default function Qr({ value, label }: { value: string; label: string }) {
  const image = useMemo(() => { const code = qrcode(0, "M"); code.addData(value); code.make(); return code.createDataURL(6, 12); }, [value]);
  return <img className="qr" src={image} alt={label} />;
}
