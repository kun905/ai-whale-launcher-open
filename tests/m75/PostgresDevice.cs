// SPDX-License-Identifier: AGPL-3.0-only
// Included only by the optional isolated PostgreSQL overlay. The fixture
// plays both parts of the pairing flow without using a browser or site JWT.
using System;
using System.IO;
using System.Net;
namespace AIWhale {
    static class PostgresDevice {
        sealed class Consent {
            public string code {get;set;}
            public bool approved {get;set;}
        }

        static Consent Website(Pair pair,bool approve){
            if(!new Uri(Net.Site).IsLoopback)throw new InvalidOperationException();
            var req=Net.Request(Net.Site+"/api/v1/user/launcher/"+(approve?"approve":"preview"));
            req.Method="POST";
            req.ContentType="application/json";
            var bytes=IO.Utf8.GetBytes(IO.Serialize(new {pair.ticket}));
            req.ContentLength=bytes.Length;
            using(var stream=req.GetRequestStream())stream.Write(bytes,0,bytes.Length);
            using(var res=(HttpWebResponse)req.GetResponse()){
                var reply=IO.Parse<APIReply<Consent>>(IO.Utf8.GetString(Net.Read(res.GetResponseStream(),4096)));
                if(reply==null || reply.code!=0 || reply.data==null)throw new InvalidDataException();
                return reply.data;
            }
        }

        internal static string Session(){
            if(File.Exists(IO.SessionFile))return IO.ReadSession();
            var pair=Net.Call<Pair>("start",null);
            var input=new {pair.secret};
            if(!Net.Call<Exchange>("exchange",input).pending || String.IsNullOrEmpty(pair.code)
                || Website(pair,false).code!=pair.code || !Website(pair,true).approved)
                throw new InvalidDataException();
            var session=Net.Call<Exchange>("exchange",input).session;
            if(String.IsNullOrEmpty(session) || !Net.Call<Exchange>("exchange",input).pending)
                throw new InvalidDataException();
            var api=new RelayApi();
            var status=api.Status(session);
            if(status.device_id!=9 || status.enabled || status.group_id!=0 || ImageAccount.Enabled(status))
                throw new InvalidDataException();
            api.Change(session,6);
            api.CheckAccess(session);
            // The shared Driver saves this via the launcher's normal DPAPI path.
            return session;
        }

        internal static int Revoke(){
            var api=new RelayApi();
            var session=IO.ReadSession();
            // Opting out of image access must not revoke the conversation key.
            api.CheckAccess(session);
            api.Revoke(session);
            try{api.Status(session);}
            catch(Notice ex){if(ex.Status==401)return 0;throw;}
            return 11;
        }
    }
}
