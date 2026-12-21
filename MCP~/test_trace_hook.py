"""No sockets, no Unity process. Load a single staged server file, mock only the final transport."""
import importlib.util,json,unittest
from pathlib import Path
from unittest.mock import patch
s=importlib.util.spec_from_file_location("xy_trace_hook",Path(__file__).with_name("xy_mcp_server.py"))
m=importlib.util.module_from_spec(s);s.loader.exec_module(m)
class Hook(unittest.TestCase):
    def test_registered(self):
        m.validate_registry()
        self.assertIn("unity_trace",m.TOOL_GROUPS["events"])
        self.assertEqual(m.ADVANCED_MESSAGES["unity_trace"],"trace_read")
    def test_mock_read_sequence(self):
        with patch.object(m.UP,"call",return_value={"ok":True,"message":'{"ok":true,"gap":true,"nextCursor":"a:1"}'}) as call:
            result=m.handle("unity_trace",{"limit":17,"cursor":"abc"})
            self.assertFalse(result.is_error)
            self.assertTrue(json.loads(result)["gap"])
            self.assertEqual(call.call_count,1)
            self.assertEqual(call.call_args.args[0],"trace_read")
            self.assertEqual(json.loads(call.call_args.args[1]),{"cursor":"abc","limit":17})
    def test_remote_mutation_not_an_option(self):
        with patch.object(m.UP,"call") as call:
            for args in [{"op":"clear"},{"event":"enter"},{"limit":257},{"limit":0},{"limit":True},{"cursor":21}]:
                self.assertTrue(m.handle("unity_trace",args).is_error)
            call.assert_not_called()
    def test_service_errors_not_success(self):
        with patch.object(m.UP,"call",return_value={"ok":True,"message":'{"ok":false,"error":"invalid cursor"}'}):
            self.assertTrue(m.handle("unity_trace",{"cursor":"bad"}).is_error)
    def test_transport_errors_not_success(self):
        with patch.object(m.UP,"call",return_value={"ok":False,"error":"unknown message type"}):
            self.assertTrue(m.handle("unity_trace",{}).is_error)
if __name__=="__main__":unittest.main(verbosity=2)
