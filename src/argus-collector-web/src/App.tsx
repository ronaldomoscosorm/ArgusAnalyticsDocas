import { Routes, Route } from "react-router-dom";
import { AppLayout } from "@/components/layout/AppLayout";
import { Toaster } from "@/components/ui/sonner";
import Monitoring from "@/pages/Monitoring";
import SessionDetail from "@/pages/SessionDetail";
import NewSession from "@/pages/NewSession";
import Cameras from "@/pages/Cameras";
import CameraEvents from "@/pages/CameraEvents";
import Analytics from "@/pages/Analytics";
import Docks from "@/pages/Docks";
import DockStays from "@/pages/DockStays";
import Notifications from "@/pages/Notifications";
import Overlays from "@/pages/Overlays";
import Signals from "@/pages/Signals";
import Plates from "@/pages/Plates";
import Quality from "@/pages/Quality";
import Shifts from "@/pages/Shifts";
import Recording from "@/pages/Recording";
import Photos from "@/pages/Photos";
import Replication from "@/pages/Replication";
import Events from "@/pages/Events";
import Imports from "@/pages/Imports";
import Diagnostics from "@/pages/Diagnostics";
import NotFound from "@/pages/NotFound";

function App() {
  return (
    <AppLayout>
      <Routes>
        <Route path="/" element={<Monitoring />} />
        <Route path="/sessoes/:id" element={<SessionDetail />} />
        <Route path="/coleta/nova" element={<NewSession />} />
        <Route path="/cameras" element={<Cameras />} />
        <Route path="/cameras/:id/eventos" element={<CameraEvents />} />
        <Route path="/eventos" element={<Events />} />
        <Route path="/analiticos" element={<Analytics />} />
        <Route path="/docas" element={<Docks />} />
        <Route path="/permanencias" element={<DockStays />} />
        <Route path="/notificacoes" element={<Notifications />} />
        <Route path="/overlay" element={<Overlays />} />
        <Route path="/sinalizadores" element={<Signals />} />
        <Route path="/placas" element={<Plates />} />
        <Route path="/qualidade" element={<Quality />} />
        <Route path="/turnos" element={<Shifts />} />
        <Route path="/gravacao" element={<Recording />} />
        <Route path="/fotos" element={<Photos />} />
        <Route path="/supabase" element={<Replication />} />
        <Route path="/importacao" element={<Imports />} />
        <Route path="/diagnostico" element={<Diagnostics />} />
        <Route path="*" element={<NotFound />} />
      </Routes>
      <Toaster richColors position="top-right" />
    </AppLayout>
  );
}

export default App;
